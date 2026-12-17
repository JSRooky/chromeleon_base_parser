using System;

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
        public DateTime? LastSaved;
        public long? SizeBytes;
        public int Progress;
        public CopyMark Mark;
    }
}
