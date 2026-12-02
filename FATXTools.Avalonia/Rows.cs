using FATX.Analyzers.Signatures;
using FATX.Formats;
using FATXTools.Database;

namespace FATXTools.Gui
{
    /// <summary>
    /// One file or folder in the file list.
    /// </summary>
    public class FileRow
    {
        public FileRow(DatabaseFile file)
        {
            File = file;
        }

        public DatabaseFile File { get; }

        public string Name => File.IsDirectory() ? File.FileName + "/" : File.FileName;
        public long SizeValue => File.IsDirectory() ? -1 : File.FileSize;
        public string Size => File.IsDirectory() ? "" : Format.Bytes(File.FileSize);
        public string Created => File.CreationTime.AsDateTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string Modified => File.LastWriteTime.AsDateTime().ToString("yyyy-MM-dd HH:mm:ss");
        public int Rank => File.GetRanking();
        public string Status => RankText(File.IsDeleted ? File.GetRanking() : 0);
        public string Path => File.GetFullPath();

        public static string RankText(int rank)
        {
            switch (rank)
            {
                case 0: return "Active";
                case 1: return "Deleted - intact";
                case 2: return "Deleted - newest of overlapping files";
                case 3: return "Deleted - partly overwritten";
                default: return "Deleted - overwritten / unknown";
            }
        }
    }

    /// <summary>
    /// One file found by the file carver.
    /// </summary>
    public class CarvedRow
    {
        public CarvedRow(int index, FileSignature signature, long imageOffset)
        {
            Index = index;
            Signature = signature;
            ImageOffsetValue = imageOffset;
        }

        public int Index { get; }
        public FileSignature Signature { get; }
        public FormatInfo Info => (Signature as CarvedFileSignature)?.Info;

        public long ImageOffsetValue { get; }
        public string ImageOffset => $"0x{ImageOffsetValue:X}";
        public string Name => Signature.FileName;
        public long SizeValue => Signature.FileSize;
        public string Size => Format.Bytes(Signature.FileSize) + (Info != null && !Info.FileSizeExact ? " (max)" : "");
        public string Type => Info?.Format ?? Signature.GetType().Name;
        public string TitleId => Info?.TitleIdString ?? "";
        public string Title => Info?.Title ?? Info?.EmbeddedName ?? "";
        public string Verification => Info == null || Info.Verification == VerificationStatus.NotChecked ? "" : Info.Verification.ToString();
        public string Location => (Signature as CarvedFileSignature)?.InAllocatedSpace == true ? "Allocated" : "Free space";
    }

    public static class Format
    {
        public static string Bytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1)
            {
                v /= 1024;
                i++;
            }
            return i == 0 ? $"{bytes} B" : $"{v:0.##} {units[i]}";
        }
    }
}
