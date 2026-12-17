using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;

namespace ChromeleonCopy
{
    internal static class VaultReader
    {
        public const int Folder = 2;
        public const int Datasource = 3;
        public const int Sequence = 4;
        private const string LiveVersion = "DEADBEEF-1F0C-4377-ACDA-96AD42820E39";

        public static List<VaultNode> Load(string server, string database, string rawFilesPath)
        {
            var nodes = new List<VaultNode>();
            var links = new List<KeyValuePair<string, string>>();
            using (var connection = new SqlConnection(ConnectionString(server, database)))
            {
                connection.Open();
                string savedColumn = SavedColumn(connection);
                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 120;
                    command.CommandText = @"
SELECT
  CONVERT(varchar(36), VERSION_OBJECT_ID),
  CONVERT(varchar(36), PARENT_ID),
  NAME,
  TYPE,
  " + savedColumn + @"
FROM CJ_VERSION
WHERE TYPE IN (2, 3, 4)
  AND VERSION_INVALIDATE_TXN_ID = @live";
                    command.Parameters.AddWithValue("@live", LiveVersion);
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            nodes.Add(new VaultNode
                            {
                                Id = reader.GetString(0),
                                ParentId = reader.GetString(1),
                                Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
                                Kind = reader.GetInt32(3),
                                LastSaved = reader.IsDBNull(4) ? (DateTime?)null : reader.GetDateTime(4)
                            });
                        }
                    }
                }

                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 120;
                    command.CommandText = @"
SELECT
  CONVERT(varchar(36), VERSION_OBJECT_ID),
  CONVERT(varchar(36), PARENT_ID)
FROM CJ_VERSION
WHERE VERSION_INVALIDATE_TXN_ID = @live";
                    command.Parameters.AddWithValue("@live", LiveVersion);
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            if (!reader.IsDBNull(1))
                            {
                                links.Add(new KeyValuePair<string, string>(reader.GetString(1), reader.GetString(0)));
                            }
                        }
                    }
                }
            }

            var byId = new Dictionary<string, VaultNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                byId[node.Id] = node;
            }

            foreach (var node in nodes)
            {
                if (node.Kind != Folder && node.Kind != Sequence)
                {
                    continue;
                }

                var parts = new List<string>();
                var cursor = node.Kind == Folder ? node : byId.ContainsKey(node.ParentId) ? byId[node.ParentId] : null;
                while (cursor != null && cursor.Kind == Folder)
                {
                    parts.Insert(0, cursor.Name);
                    cursor = byId.ContainsKey(cursor.ParentId) ? byId[cursor.ParentId] : null;
                }

                node.FolderPath = string.Join("/", parts);
            }

            AttachSizes(nodes, links, rawFilesPath);
            return nodes;
        }

        private static string SavedColumn(SqlConnection connection)
        {
            var version = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var transaction = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
SELECT TABLE_NAME, COLUMN_NAME
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME IN ('CJ_VERSION', 'CJ_TRANSACTION')";
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var table = reader.GetString(0);
                        var column = reader.GetString(1);
                        if (table.Equals("CJ_VERSION", StringComparison.OrdinalIgnoreCase))
                        {
                            version.Add(column);
                        }
                        else
                        {
                            transaction.Add(column);
                        }
                    }
                }
            }

            string created = Pick(version, "VERSION_CREATE_TXN_ID", "CREATE_TXN_ID");
            string txnId = Pick(transaction, "ID", "TRANSACTION_ID");
            string when = Pick(transaction, "START_TIME", "CREATION_TIME", "TIME", "END_TIME");
            if (created == null || txnId == null || when == null)
            {
                return "CAST(NULL AS datetime)";
            }

            return "(SELECT TOP 1 t." + Bracket(when) + " FROM CJ_TRANSACTION t WHERE t." + Bracket(txnId) + " = CJ_VERSION." + Bracket(created) + ")";
        }

        private static string Pick(HashSet<string> columns, params string[] names)
        {
            foreach (string name in names)
            {
                if (columns.Contains(name))
                {
                    return name;
                }
            }

            return null;
        }

        private static string Bracket(string name)
        {
            return "[" + name.Replace("]", "]]") + "]";
        }

        private static void AttachSizes(List<VaultNode> nodes, List<KeyValuePair<string, string>> links, string rawFilesPath)
        {
            var files = IndexRawFiles(rawFilesPath);
            var children = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in links)
            {
                if (!children.TryGetValue(link.Key, out List<string> list))
                {
                    list = new List<string>();
                    children[link.Key] = list;
                }

                list.Add(link.Value);
            }

            foreach (var node in nodes)
            {
                if (node.Kind != Sequence)
                {
                    continue;
                }

                node.SizeBytes = files == null ? (long?)null : SumSize(node.Id, children, files, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }
        }

        private static Dictionary<string, long> IndexRawFiles(string rawFilesPath)
        {
            if (string.IsNullOrEmpty(rawFilesPath) || !Directory.Exists(rawFilesPath))
            {
                return null;
            }

            var files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.EnumerateFiles(rawFilesPath, "*", SearchOption.AllDirectories))
            {
                string key = FileKey(Path.GetFileNameWithoutExtension(path));
                if (key == null)
                {
                    continue;
                }

                long length = new FileInfo(path).Length;
                files[key] = files.TryGetValue(key, out long already) ? already + length : length;
            }

            return files;
        }

        private static long SumSize(string id, Dictionary<string, List<string>> children, Dictionary<string, long> files, HashSet<string> seen)
        {
            if (!seen.Add(id))
            {
                return 0;
            }

            long total = 0;
            string key = FileKey(id);
            if (key != null && files.TryGetValue(key, out long length))
            {
                total += length;
            }

            if (children.TryGetValue(id, out List<string> list))
            {
                foreach (string child in list)
                {
                    total += SumSize(child, children, files, seen);
                }
            }

            return total;
        }

        private static string FileKey(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            string hex = name.Replace("-", "");
            if (hex.Length != 32)
            {
                return null;
            }

            foreach (char ch in hex)
            {
                bool digit = ch >= '0' && ch <= '9';
                bool lower = ch >= 'a' && ch <= 'f';
                bool upper = ch >= 'A' && ch <= 'F';
                if (!digit && !lower && !upper)
                {
                    return null;
                }
            }

            return hex.ToUpper(CultureInfo.InvariantCulture);
        }

        private static string ConnectionString(string server, string database)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = server,
                InitialCatalog = database,
                IntegratedSecurity = true,
                ConnectTimeout = 15
            };
            return builder.ConnectionString;
        }
    }
}
