namespace ChromeleonCopy
{
    internal enum CopyMark
    {
        None,
        Running,
        Done,
        Present,
        Failed
    }

    internal sealed class VaultNode
    {
        public string Id;
        public string ParentId;
        public string Name;
        public int Kind;
        public string FolderPath;
        public int Progress;
        public CopyMark Mark;
    }
}
