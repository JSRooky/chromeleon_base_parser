using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ChromeleonCopy
{
    internal sealed class MainForm : Form
    {
        private const string DefaultBase = @"C:\ProgramData\Dionex\Chromeleon\DataVaults\ChromeleonLocal";
        private readonly TextBox baseBox = new TextBox();
        private readonly TextBox destinationBox = new TextBox();
        private readonly SequenceTree tree = new SequenceTree();
        private readonly Panel columnHeader = new Panel();
        private readonly Dictionary<VaultNode, TreeNode> sequenceNodes = new Dictionary<VaultNode, TreeNode>();
        private readonly Button loadButton = new Button();
        private readonly Button compareButton = new Button();
        private readonly Button copyButton = new Button();
        private readonly Label status = new Label();
        private readonly Label queueLabel = new Label();
        private bool checking;
        private bool copying;
        private const int ProgressBarWidth = 76;

        public MainForm()
        {
            Text = "Chromeleon";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(760, 640);
            MinimumSize = new Size(640, 480);
            Font = new Font("Segoe UI", 9);

            var baseLabel = new Label { Text = "База", AutoSize = true, Location = new Point(12, 12) };
            baseBox.Location = new Point(12, 32);
            baseBox.Width = 620;
            baseBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            baseBox.Text = DefaultBase;
            var baseBrowse = new Button { Text = "Обзор", Location = new Point(640, 30), Width = 100, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            baseBrowse.Click += (sender, args) => BrowseFolder(baseBox, "Каталог базы Chromeleon");

            loadButton.Text = "Прочитать дерево";
            loadButton.Location = new Point(12, 64);
            loadButton.Width = 160;
            loadButton.Click += (sender, args) => LoadTree();

            columnHeader.Location = new Point(12, 96);
            columnHeader.Size = new Size(728, 18);
            columnHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            columnHeader.Paint += DrawColumnHeader;
            tree.Resize += (sender, args) => columnHeader.Invalidate();

            tree.Location = new Point(12, 114);
            tree.Size = new Size(728, 322);
            tree.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            tree.CheckBoxes = true;
            tree.HideSelection = false;
            tree.ItemHeight = 20;
            tree.Indent = 19;
            tree.ShowLines = true;
            tree.FullRowSelect = false;
            tree.DrawMode = TreeViewDrawMode.OwnerDrawText;
            tree.DrawNode += DrawTreeNode;
            tree.AfterCheck += TreeAfterCheck;

            var toLabel = new Label { Text = "Куда копировать", AutoSize = true, Location = new Point(12, 448) };
            toLabel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            destinationBox.Location = new Point(130, 444);
            destinationBox.Width = 500;
            destinationBox.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            var toBrowse = new Button { Text = "Обзор", Location = new Point(640, 442), Width = 100, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            toBrowse.Click += (sender, args) => BrowseFolder(destinationBox, "Куда копировать сиквенсы");

            compareButton.Text = "Сравнить";
            compareButton.Location = new Point(12, 478);
            compareButton.Width = 120;
            compareButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            compareButton.Click += (sender, args) => CompareDestination();

            copyButton.Text = "Копировать";
            copyButton.Location = new Point(140, 478);
            copyButton.Width = 120;
            copyButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            copyButton.Click += (sender, args) => CopyChecked();

            status.AutoSize = false;
            status.Location = new Point(12, 512);
            status.Size = new Size(728, 78);
            status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            status.Text = "Отметьте сиквенсы или папки. Папка копируется вместе с вложенными папками.";

            queueLabel.AutoSize = false;
            queueLabel.Location = new Point(12, 596);
            queueLabel.Size = new Size(728, 22);
            queueLabel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            queueLabel.Font = new Font(Font, FontStyle.Bold);
            queueLabel.Text = "В очереди: 0    Скопировано: 0";

            Controls.AddRange(new Control[]
            {
                baseLabel, baseBox, baseBrowse, loadButton, columnHeader, tree,
                toLabel, destinationBox, toBrowse, compareButton, copyButton, status, queueLabel
            });
        }

        private static void BrowseFolder(TextBox target, string description)
        {
            using (var dialog = new FolderBrowserDialog { Description = description })
            {
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    target.Text = dialog.SelectedPath;
                }
            }
        }

        private void LoadTree()
        {
            string database;
            try
            {
                database = DatabaseName(baseBox.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message);
                return;
            }

            try
            {
                List<VaultNode> nodes = VaultReader.Load(@"localhost\SQLEXPRESS", database, Path.Combine(baseBox.Text, "RawFiles"));
                tree.BeginUpdate();
                tree.Nodes.Clear();
                sequenceNodes.Clear();
                var byParent = new Dictionary<string, List<VaultNode>>(StringComparer.OrdinalIgnoreCase);
                foreach (var node in nodes)
                {
                    if (!byParent.TryGetValue(node.ParentId ?? "", out List<VaultNode> list))
                    {
                        list = new List<VaultNode>();
                        byParent[node.ParentId ?? ""] = list;
                    }

                    list.Add(node);
                }

                foreach (var list in byParent.Values)
                {
                    list.Sort((left, right) =>
                    {
                        int folderOrder = (right.Kind == VaultReader.Folder ? 1 : 0) - (left.Kind == VaultReader.Folder ? 1 : 0);
                        return folderOrder != 0 ? folderOrder : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
                    });
                }

                foreach (var root in nodes.Where(node => node.Kind == VaultReader.Datasource).OrderBy(node => node.Name))
                {
                    tree.Nodes.Add(CreateNode(root, byParent));
                }

                tree.ExpandAll();
                status.Text = "Дерево прочитано. Отметьте, что копировать.";
                RefreshQueuePreview();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message);
            }
            finally
            {
                tree.EndUpdate();
            }
        }

        private TreeNode CreateNode(VaultNode vaultNode, Dictionary<string, List<VaultNode>> byParent)
        {
            var treeNode = new TreeNode(vaultNode.Name) { Tag = vaultNode };
            if (vaultNode.Kind == VaultReader.Sequence)
            {
                sequenceNodes[vaultNode] = treeNode;
            }
            if (byParent.TryGetValue(vaultNode.Id, out List<VaultNode> children))
            {
                foreach (var child in children)
                {
                    treeNode.Nodes.Add(CreateNode(child, byParent));
                }
            }

            return treeNode;
        }

        private const int LabelGap = 10;
        private const int DateColumnWidth = 132;
        private const int SizeColumnWidth = 56;
        private const int ColumnGap = 8;

        private void SequenceColumns(out int dateLeft, out int sizeLeft, out int barLeft)
        {
            barLeft = tree.ClientSize.Width - ProgressBarWidth - 6;
            sizeLeft = barLeft - SizeColumnWidth - ColumnGap;
            dateLeft = sizeLeft - DateColumnWidth - ColumnGap;
        }

        private void DrawColumnHeader(object sender, PaintEventArgs e)
        {
            SequenceColumns(out int dateLeft, out int sizeLeft, out int barLeft);
            int inset = tree.ClientRectangle.X;
            var date = new Rectangle(dateLeft + inset, 0, DateColumnWidth, columnHeader.Height);
            var size = new Rectangle(sizeLeft + inset, 0, SizeColumnWidth, columnHeader.Height);
            TextRenderer.DrawText(e.Graphics, "Сохранён", Font, date, SystemColors.GrayText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, "МБ", Font, size, SystemColors.GrayText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }

        private void DrawTreeNode(object sender, DrawTreeNodeEventArgs e)
        {
            var vaultNode = e.Node.Tag as VaultNode;
            bool sequence = vaultNode != null && vaultNode.Kind == VaultReader.Sequence;
            if (vaultNode == null)
            {
                e.DrawDefault = true;
                return;
            }

            e.DrawDefault = false;
            bool selected = (e.State & TreeNodeStates.Selected) != 0;
            Color back = selected ? SystemColors.Highlight : tree.BackColor;
            Color fore = sequence && vaultNode.Mark == CopyMark.Present
                ? Color.Gray
                : selected ? SystemColors.HighlightText : tree.ForeColor;
            SequenceColumns(out int dateLeft, out int sizeLeft, out int barLeft);
            int textLeft = e.Bounds.X + LabelGap;
            int textRight = sequence ? dateLeft - 6 : tree.ClientSize.Width - 8;
            var textBounds = new Rectangle(textLeft, e.Bounds.Y, Math.Max(0, textRight - textLeft), e.Bounds.Height);
            var rowBounds = sequence
                ? new Rectangle(textLeft, e.Bounds.Y, Math.Max(0, sizeLeft + SizeColumnWidth - textLeft), e.Bounds.Height)
                : textBounds;
            using (var brush = new SolidBrush(back))
            {
                e.Graphics.FillRectangle(brush, rowBounds);
            }
            TextRenderer.DrawText(e.Graphics, vaultNode.Name, tree.Font, textBounds, fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (sequence)
            {
                var dateBounds = new Rectangle(dateLeft, e.Bounds.Y, DateColumnWidth, e.Bounds.Height);
                var sizeBounds = new Rectangle(sizeLeft, e.Bounds.Y, SizeColumnWidth, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, SavedText(vaultNode), tree.Font, dateBounds, fore,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(e.Graphics, SizeText(vaultNode), tree.Font, sizeBounds, fore,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            }

            if (!sequence)
            {
                return;
            }

            int barWidth = ProgressBarWidth;
            var previousClip = e.Graphics.Clip;
            e.Graphics.SetClip(tree.ClientRectangle);
            var bar = new Rectangle(barLeft, e.Bounds.Y + 3, barWidth, Math.Max(8, e.Bounds.Height - 6));
            DrawProgressBar(e.Graphics, bar, vaultNode);
            e.Graphics.Clip = previousClip;
        }

        private static string SavedText(VaultNode vaultNode)
        {
            return vaultNode.LastSaved.HasValue
                ? vaultNode.LastSaved.Value.ToString("dd.MM.yyyy HH:mm")
                : "—";
        }

        private static string SizeText(VaultNode vaultNode)
        {
            return vaultNode.SizeBytes.HasValue
                ? (vaultNode.SizeBytes.Value / 1048576.0).ToString("0.0", CultureInfo.CurrentCulture)
                : "—";
        }

        private static void DrawProgressBar(Graphics graphics, Rectangle bar, VaultNode vaultNode)
        {
            using (var track = new SolidBrush(Color.FromArgb(230, 230, 230)))
            using (var border = new Pen(Color.FromArgb(180, 180, 180)))
            {
                graphics.FillRectangle(track, bar);
                graphics.DrawRectangle(border, bar);
            }

            int width = vaultNode.Mark == CopyMark.None ? 0 : Math.Max(0, (bar.Width - 2) * Math.Max(0, Math.Min(100, vaultNode.Progress)) / 100);
            Color fill = vaultNode.Mark == CopyMark.Failed
                ? Color.FromArgb(196, 70, 70)
                : vaultNode.Mark == CopyMark.Present
                    ? Color.FromArgb(150, 150, 150)
                    : Color.FromArgb(70, 150, 70);
            if (width > 0)
            {
                using (var brush = new SolidBrush(fill))
                {
                    graphics.FillRectangle(brush, bar.X + 1, bar.Y + 1, width, bar.Height - 1);
                }
            }

            string caption = vaultNode.Mark == CopyMark.None
                ? ""
                : vaultNode.Mark == CopyMark.Failed
                    ? "ошибка"
                    : vaultNode.Mark == CopyMark.Present
                        ? "есть"
                        : vaultNode.Mark == CopyMark.Done
                            ? "готово"
                            : vaultNode.Progress + "%";
            TextRenderer.DrawText(graphics, caption, SystemFonts.SmallCaptionFont, bar, Color.Black,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private void TreeAfterCheck(object sender, TreeViewEventArgs e)
        {
            if (checking || e.Node == null)
            {
                return;
            }

            checking = true;
            SetChildren(e.Node, e.Node.Checked);
            checking = false;
            RefreshQueuePreview();
        }

        private static void SetChildren(TreeNode node, bool check)
        {
            foreach (TreeNode child in node.Nodes)
            {
                child.Checked = check;
                SetChildren(child, check);
            }
        }

        private void CompareDestination()
        {
            CompareDestination(true);
        }

        private void CompareDestination(bool writeStatus)
        {
            if (!Directory.Exists(destinationBox.Text))
            {
                MessageBox.Show(this, "Укажите существующую папку назначения.");
                return;
            }

            int present = 0;
            int missing = 0;
            foreach (TreeNode node in AllNodes())
            {
                var vaultNode = node.Tag as VaultNode;
                if (vaultNode == null || vaultNode.Kind != VaultReader.Sequence)
                {
                    continue;
                }

                bool exists = File.Exists(SequenceFile(destinationBox.Text, vaultNode));
                if (exists)
                {
                    if (vaultNode.Mark != CopyMark.Done)
                    {
                        vaultNode.Mark = CopyMark.Present;
                        vaultNode.Progress = 100;
                    }

                    present++;
                }
                else if (vaultNode.Mark == CopyMark.Present)
                {
                    vaultNode.Mark = CopyMark.None;
                    vaultNode.Progress = 0;
                    missing++;
                }
                else
                {
                    missing++;
                }
            }

            tree.Invalidate();

            if (writeStatus)
            {
                status.Text = "В папке назначения уже есть " + present + " сиквенсов, нет " + missing + ".";
            }
        }

        private async void CopyChecked()
        {
            string database;
            try
            {
                database = DatabaseName(baseBox.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message);
                return;
            }

            if (!Directory.Exists(destinationBox.Text))
            {
                MessageBox.Show(this, "Укажите существующую папку назначения.");
                return;
            }

            var selected = new List<VaultNode>();
            foreach (TreeNode node in AllNodes())
            {
                var vaultNode = node.Tag as VaultNode;
                if (vaultNode != null && vaultNode.Kind == VaultReader.Sequence && node.Checked)
                {
                    selected.Add(vaultNode);
                }
            }

            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Отметьте хотя бы один сиквенс.");
                return;
            }

            SetBusy(true);
            copying = true;
            int total = selected.Count;
            int copied = 0;
            int skipped = 0;
            int failed = 0;
            string destination = destinationBox.Text;
            ShowQueue(total, copied, "Копирование…");
            try
            {
                foreach (var vaultNode in selected)
                {
                    string target = SequenceFile(destination, vaultNode);
                    string relative = RelativeCaption(vaultNode);
                    if (File.Exists(target))
                    {
                        skipped++;
                        vaultNode.Mark = CopyMark.Present;
                        vaultNode.Progress = 100;
                        RepaintSequence(vaultNode);
                        ShowQueue(total, copied, relative + " — пропуск, файл уже есть");
                        continue;
                    }

                    vaultNode.Mark = CopyMark.Running;
                    vaultNode.Progress = 0;
                    RepaintSequence(vaultNode);
                    ShowQueue(total, copied, relative);
                    try
                    {
                        string folder = Path.GetDirectoryName(target);
                        Directory.CreateDirectory(folder);
                        await Task.Run(() => CmbxExporter.Export(database, vaultNode.FolderPath, vaultNode.Name, folder, percent =>
                        {
                            int value = Math.Max(0, Math.Min(100, percent));
                            if (value == vaultNode.Progress)
                            {
                                return;
                            }

                            BeginInvoke(new Action(() =>
                            {
                                if (vaultNode.Progress == value && vaultNode.Mark == CopyMark.Running)
                                {
                                    return;
                                }

                                vaultNode.Progress = value;
                                vaultNode.Mark = CopyMark.Running;
                                RepaintSequence(vaultNode);
                            }));
                        }));
                        copied++;
                        vaultNode.Mark = CopyMark.Done;
                        vaultNode.Progress = 100;
                        RepaintSequence(vaultNode);
                        ShowQueue(total, copied, relative);
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        if (File.Exists(target))
                        {
                            File.Delete(target);
                        }

                        vaultNode.Mark = CopyMark.Failed;
                        RepaintSequence(vaultNode);
                        ShowQueue(total, copied, relative + " — ошибка: " + ex.GetBaseException().Message);
                    }
                }
            }
            finally
            {
                copying = false;
                SetBusy(false);
            }

            ShowQueue(total, copied, "Скопировано " + copied + " из " + total + ", пропущено " + skipped + ", ошибок " + failed + ".");
            CompareDestination(false);
        }

        private void ShowQueue(int total, int copied, string detail)
        {
            queueLabel.Text = "В очереди: " + total + "    Скопировано: " + copied;
            if (detail != null)
            {
                status.Text = detail;
            }
        }

        private void RefreshQueuePreview()
        {
            if (copying)
            {
                return;
            }

            int queued = 0;
            foreach (TreeNode node in AllNodes())
            {
                var vaultNode = node.Tag as VaultNode;
                if (vaultNode != null && vaultNode.Kind == VaultReader.Sequence && node.Checked)
                {
                    queued++;
                }
            }

            queueLabel.Text = "В очереди: " + queued + "    Скопировано: 0";
        }

        private static string SequenceFile(string destination, VaultNode vaultNode)
        {
            string folder = destination;
            if (!string.IsNullOrEmpty(vaultNode.FolderPath))
            {
                foreach (string part in vaultNode.FolderPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    folder = Path.Combine(folder, part);
                }
            }

            return Path.Combine(folder, vaultNode.Name + ".cmbx");
        }

        private static string RelativeCaption(VaultNode vaultNode)
        {
            return string.IsNullOrEmpty(vaultNode.FolderPath)
                ? vaultNode.Name
                : vaultNode.FolderPath + "/" + vaultNode.Name;
        }

        private void RepaintSequence(VaultNode vaultNode)
        {
            if (!sequenceNodes.TryGetValue(vaultNode, out TreeNode node) || !node.IsVisible)
            {
                return;
            }

            Rectangle row = node.Bounds;
            int barLeft = tree.ClientSize.Width - ProgressBarWidth - 8;
            tree.Invalidate(new Rectangle(Math.Min(row.X, barLeft), row.Y, tree.ClientSize.Width - Math.Min(row.X, barLeft), row.Height));
        }

        private IEnumerable<TreeNode> AllNodes()
        {
            foreach (TreeNode node in tree.Nodes)
            {
                foreach (TreeNode child in Walk(node))
                {
                    yield return child;
                }
            }
        }

        private static IEnumerable<TreeNode> Walk(TreeNode node)
        {
            yield return node;
            foreach (TreeNode child in node.Nodes)
            {
                foreach (TreeNode nested in Walk(child))
                {
                    yield return nested;
                }
            }
        }

        private void SetBusy(bool busy)
        {
            loadButton.Enabled = !busy;
            compareButton.Enabled = !busy;
            copyButton.Enabled = !busy;
        }

        private static string DatabaseName(string basePath)
        {
            if (!Directory.Exists(basePath))
            {
                throw new DirectoryNotFoundException("Каталог базы не найден.");
            }

            string[] files = Directory.GetFiles(basePath, "*.mdf");
            if (files.Length != 1)
            {
                throw new InvalidOperationException("В каталоге базы должен быть один файл .mdf.");
            }

            if (!Directory.Exists(Path.Combine(basePath, "RawFiles")))
            {
                throw new DirectoryNotFoundException("В каталоге базы нет папки RawFiles.");
            }

            return Path.GetFileNameWithoutExtension(files[0]);
        }
    }

    internal sealed class SequenceTree : TreeView
    {
        private const int TvmSetExtendedStyle = 0x1100 + 44;
        private const int TvsExDoubleBuffer = 0x0004;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ItemHeight = 20;
            Indent = 19;
            SendMessage(Handle, TvmSetExtendedStyle, (IntPtr)TvsExDoubleBuffer, (IntPtr)TvsExDoubleBuffer);
            SetWindowTheme(Handle, "explorer", null);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);
    }
}
