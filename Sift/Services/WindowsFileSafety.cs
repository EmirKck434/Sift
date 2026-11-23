using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Sift.Models;

namespace Sift.Services;

// Sabit Kernel32 bildirimleri: dinamik yükleyici/işaretçi çözümleme veya ayrıcalık yükseltme yok.
// Yalnızca yerel NTFS ve sınırlı uzunluktaki normal Win32 yolları kabul edilir.
internal static class WindowsFileSafety
{
    private const uint ReadAttributesAndTraverse = 0x80 | 0x20;
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x10000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;

    internal sealed class DirectoryLock(string path, SafeFileHandle handle, string physicalPath) : IDisposable
    {
        public string Path { get; } = path;
        public SafeFileHandle Handle { get; } = handle;
        public string PhysicalPath { get; } = physicalPath;
        public void Dispose() => Handle.Dispose();
    }

    internal sealed class DirectoryChain : IDisposable
    {
        private readonly List<DirectoryLock> locks = [];
        public DirectoryLock Last => locks[^1];
        public List<string> Missing { get; } = [];
        public void Add(DirectoryLock value) => locks.Add(value);
        public void Validate()
        {
            foreach (var entry in locks)
            {
                var info = Information(entry.Handle);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || (info.Attributes & FileAttributes.Directory) == 0
                    || !FinalPath(entry.Handle, 1).TrimEnd('\\').Equals(entry.PhysicalPath, StringComparison.Ordinal))
                    throw new IOException("Açık üst klasörün fiziksel yolu/özellikleri değişmiş.");
                ValidateCanonicalName(entry.Handle, entry.Path);
            }
        }
        public void Dispose() { for (int i = locks.Count - 1; i >= 0; i--) locks[i].Dispose(); }
    }

    internal static void RequirePath(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException("Fiziksel doğrulama yalnızca Windows üzerinde desteklenir.");
        string normalized = PreviewPathService.NormalizeFolder(path);
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal) || normalized.Length > 240 || normalized.Contains('~'))
            throw new NotSupportedException("Ağ/aygıt, 240 karakterden uzun veya ~ içeren belirsiz yollar desteklenmiyor.");
        var drive = new DriveInfo(System.IO.Path.GetPathRoot(normalized)!);
        if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Fiziksel kimlik doğrulaması yalnızca yerel sabit NTFS disklerde desteklenir.");
    }

    internal static SafeFileHandle OpenFile(string path, bool forMove)
    {
        RequirePath(path);
        return Open(path, GenericRead | (forMove ? DeleteAccess : 0), OpenReparsePoint);
    }

    // Yalnızca metadata envanteri: içerik okunmaz ve bu tanıtıcıyla taşıma yapılmaz.
    // Aktif yazıcıyı engellemeden eski dosya kimliklerini başlangıçta kaydedebilmek için.
    internal static SafeFileHandle OpenForObservation(string path)
    {
        RequirePath(path);
        return Open(path, 0x80 /* FILE_READ_ATTRIBUTES */, OpenReparsePoint, 7 /* READ | WRITE | DELETE */);
    }

    internal static SafeFileHandle OpenExclusiveRead(string path)
    {
        RequirePath(path);
        return Open(path, GenericRead, OpenReparsePoint, 0 /* FileShare.None */);
    }

    private static SafeFileHandle Open(string path, uint access, uint flags, uint sharing = 1)
    {
        try
        {
            // Kaynak/üstlerde READ; yalnızca taşımanın hedef dizininde READ | WRITE. DELETE paylaşılmaz.
            var handle = CreateFile(path, access, sharing, IntPtr.Zero, 3 /* OPEN_EXISTING */, flags, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw NativeError(error, $"CreateFileW: dosya/klasör güvenli paylaşım koşullarıyla açılamadı. Yol: {path}. "
                    + $"İstenen erişim: 0x{access:X8}; paylaşım maskesi: 0x{sharing:X8}.");
            }
            return handle;
        }
        catch (Exception ex) when (IsInteropUnavailable(ex)) { throw Unsupported(ex); }
    }

    internal static DirectoryLock OpenDirectory(string path, bool moveTarget = false)
    {
        RequirePath(path);
        var handle = Open(path, ReadAttributesAndTraverse, OpenReparsePoint | BackupSemantics,
            moveTarget ? 3u /* FILE_SHARE_READ | FILE_SHARE_WRITE */ : 1u);
        try
        {
            var info = Information(handle);
            RequireNtfs(handle, info.VolumeSerial);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || (info.Attributes & FileAttributes.Directory) == 0)
                throw new IOException("Normal klasör olmayan veya bağlantı içeren yol reddedildi.");
            ValidateCanonicalName(handle, path);
            return new DirectoryLock(path, handle, FinalPath(handle, 1).TrimEnd('\\'));
        }
        catch { handle.Dispose(); throw; }
    }

    internal static DirectoryChain LockDirectories(string folder, bool allowMissing, bool moveTarget = false)
    {
        RequirePath(folder);
        var chain = new DirectoryChain();
        try
        {
            string root = System.IO.Path.GetPathRoot(folder)!;
            chain.Add(OpenDirectory(root, moveTarget && System.IO.Path.TrimEndingDirectorySeparator(folder) == System.IO.Path.TrimEndingDirectorySeparator(root)));
            string current = System.IO.Path.TrimEndingDirectorySeparator(root);
            foreach (string segment in folder[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = System.IO.Path.Combine(current, segment);
                if (chain.Missing.Count > 0) { chain.Missing.Add(current); continue; }
                try
                {
                    var next = OpenDirectory(current, moveTarget && current.Equals(
                        System.IO.Path.TrimEndingDirectorySeparator(folder), StringComparison.Ordinal));
                    if (!SameParent(next.PhysicalPath, chain.Last.PhysicalPath))
                    {
                        next.Dispose();
                        throw new IOException("Klasörün fiziksel üst yolu uyuşmuyor.");
                    }
                    chain.Add(next);
                }
                catch (FileNotFoundException) when (allowMissing) { chain.Missing.Add(current); }
                catch (DirectoryNotFoundException) when (allowMissing) { chain.Missing.Add(current); }
            }
            return chain;
        }
        catch { chain.Dispose(); throw; }
    }

    internal static void ValidateCanonicalName(SafeFileHandle handle, string requested)
    {
        string dos = FinalPath(handle, 0);
        if (!dos.StartsWith(@"\\?\", StringComparison.Ordinal) || dos.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Yerel fiziksel DOS yolu doğrulanamadı.");
        if (!System.IO.Path.TrimEndingDirectorySeparator(dos[4..]).Equals(
            System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(requested)), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Kısa ad, alternatif disk eşlemesi veya fiziksel yol uyuşmazlığı reddedildi.");
    }

    internal static string FinalPath(SafeFileHandle handle, uint volumeFormat)
    {
        try
        {
            var buffer = new StringBuilder(32768);
            uint length = GetFinalPathName(handle, buffer, (uint)buffer.Capacity, volumeFormat);
            if (length == 0) throw NativeError(Marshal.GetLastWin32Error(),
                $"GetFinalPathNameByHandleW: fiziksel yol okunamadı (yol türü: {volumeFormat}).");
            if (length >= buffer.Capacity) throw new NotSupportedException("Fiziksel yol desteklenen sınırı aşıyor.");
            string path = buffer.ToString();
            if (volumeFormat == 1 && (!path.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || !path.Contains(@"}\")))
                throw new NotSupportedException("Fiziksel hacim GUID yolu doğrulanamadı.");
            return path;
        }
        catch (Exception ex) when (IsInteropUnavailable(ex)) { throw Unsupported(ex); }
    }

    internal static NativeInformation Information(SafeFileHandle handle)
    {
        try
        {
            if (!GetFileInformation(handle, out var info)) throw NativeError(Marshal.GetLastWin32Error(),
                "GetFileInformationByHandle: dosya kimliği okunamadı.");
            return info;
        }
        catch (Exception ex) when (IsInteropUnavailable(ex)) { throw Unsupported(ex); }
    }

    internal static FileIdentity Identity(SafeFileHandle handle, string requested)
    {
        ValidateCanonicalName(handle, requested);
        var info = Information(handle);
        RequireNtfs(handle, info.VolumeSerial);
        ulong id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || id == 0 || info.LinkCount != 1)
            throw new NotSupportedException("Normal tek bağlantılı dosya kimliği doğrulanamadı; hard link/bağlantı reddedildi.");
        return new FileIdentity(FinalPath(handle, 1), info.VolumeSerial, id, info.LinkCount);
    }

    private static void RequireNtfs(SafeFileHandle handle, uint expectedSerial)
    {
        try
        {
            var format = new StringBuilder(261);
            if (!GetVolumeInformation(handle, IntPtr.Zero, 0, out uint serial, out _, out _, format, (uint)format.Capacity))
                throw NativeError(Marshal.GetLastWin32Error(),
                    "GetVolumeInformationByHandleW: açık nesnenin dosya sistemi doğrulanamadı.");
            if (serial != expectedSerial || !format.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Açık nesnenin NTFS hacim kimliği doğrulanamadı.");
        }
        catch (Exception ex) when (IsInteropUnavailable(ex)) { throw Unsupported(ex); }
    }

    internal static bool SameParent(string child, string parent)
        => child[..child.LastIndexOf('\\')].Equals(parent, StringComparison.Ordinal);
    internal static bool IsWithin(string child, string parent)
        => child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.Ordinal);
    internal static string Volume(string physical) => physical[..(physical.IndexOf('}') + 1)];

    internal static void Rename(SafeFileHandle source, DirectoryLock target, string fileName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." || fileName.EndsWith('.') || fileName.EndsWith(' ')
            || fileName.Length > 255 || fileName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new NotSupportedException("Hedef dosya adı desteklenmiyor.");
        string physicalFolder = VerifiedTargetPath(target);
        if (!Volume(FinalPath(source, 1)).Equals(Volume(physicalFolder), StringComparison.Ordinal))
            throw new NotSupportedException("Açık kaynak ve hedef farklı fiziksel hacimlerde.");
        // Kullanıcı yolu değil, açık ve doğrulanmış hedef tanıtıcısının hacim GUID yolu.
        byte[] buffer = BuildAbsoluteRenameBuffer(physicalFolder + "\\" + fileName);
        var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            if (!VerifiedTargetPath(target).Equals(physicalFolder, StringComparison.Ordinal))
                throw new IOException("Hedefin fiziksel yolu taşıma öncesinde değişti.");
            cancellationToken.ThrowIfCancellationRequested(); // Başarılı rename sonrasında iptal kontrolü yoktur.
            if (!SetFileInformation(source, 3 /* FileRenameInfo */, pinned.AddrOfPinnedObject(), (uint)buffer.Length))
                throw NativeError(Marshal.GetLastWin32Error(),
                    "SetFileInformationByHandle(FileRenameInfo): handle tabanlı taşıma reddedildi; üzerine yazma veya kopyala-sil yapılmadı.");
        }
        catch (Exception ex) when (IsInteropUnavailable(ex)) { throw Unsupported(ex); }
        finally { pinned.Free(); GC.KeepAlive(target.Handle); }
    }

    private static string VerifiedTargetPath(DirectoryLock target)
    {
        var info = Information(target.Handle);
        RequireNtfs(target.Handle, info.VolumeSerial);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || (info.Attributes & FileAttributes.Directory) == 0)
            throw new IOException("Hedef normal klasör değil veya reparse point'e dönüşmüş.");
        ValidateCanonicalName(target.Handle, target.Path);
        string physical = FinalPath(target.Handle, 1).TrimEnd('\\');
        if (!physical.Equals(target.PhysicalPath, StringComparison.Ordinal))
            throw new IOException("Hedef klasörün doğrulanmış fiziksel yolu değişmiş.");
        return physical;
    }

    private static byte[] BuildAbsoluteRenameBuffer(string physicalDestination)
    {
        if (IntPtr.Size is not (4 or 8)) throw new NotSupportedException("Desteklenmeyen tanıtıcı mimarisi.");
        int lengthOffset = Marshal.OffsetOf<RenameBufferHeader>(nameof(RenameBufferHeader.FileNameLength)).ToInt32();
        int nameOffset = Marshal.OffsetOf<RenameBufferHeader>(nameof(RenameBufferHeader.FileName)).ToInt32();
        // Geçersiz UTF-16'yı farklı bir dosya adına dönüştürmek yerine reddet.
        byte[] name = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true)
            .GetBytes(physicalDestination);
        var buffer = new byte[Math.Max(Marshal.SizeOf<RenameBufferHeader>(), checked(nameOffset + name.Length + 2))];
        // Sıfırlanmış union: ReplaceIfExists=FALSE. Sıfırlanmış pointer: RootDirectory=NULL.
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(lengthOffset), checked((uint)name.Length));
        name.CopyTo(buffer, nameOffset); // Sonda UTF-16 NUL var; FileNameLength buna dahil değildir.
        return buffer;
    }

    private static Exception NativeError(int code, string message)
    {
        var nativeError = new Win32Exception(code);
        string hint = code switch
        {
            32 => "Paylaşım çakışması: açık tanıtıcı Sift'e veya başka bir sürece ait olabilir; yalnızca dosyanın başka programda açık olduğunu varsaymayın.",
            87 => "Windows çağrının parametrelerini reddetti; reddedilen alan bu hata kodundan tek başına belirlenemez.",
            _ => ""
        };
        // Sonuç tablosuna ex.Message aktarılır; sistem hatası yalnızca InnerException içinde kalmamalı.
        string detail = $"{message}\nWindows hata kodu: {code} (0x{code:X8}). {nativeError.Message}";
        if (hint.Length > 0) detail += "\n" + hint;
        return code switch
        {
            2 => new FileNotFoundException(detail),
            3 => new DirectoryNotFoundException(detail),
            _ => new IOException(detail, nativeError)
        };
    }
    private static bool IsInteropUnavailable(Exception ex) => ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;
    private static NotSupportedException Unsupported(Exception ex) => new("Windows fiziksel doğrulama/taşıma API'si kullanılamıyor. Güvensiz yedek yönteme geçilmedi.", ex);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeTime
    {
        public uint Low, High;
        public readonly DateTime Utc => DateTime.FromFileTimeUtc(((long)High << 32) | Low);
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeInformation
    {
        public FileAttributes Attributes;
        public NativeTime Created, Accessed, Modified;
        public uint VolumeSerial, SizeHigh, SizeLow, LinkCount, IndexHigh, IndexLow;
        public readonly long Length => checked((long)(((ulong)SizeHigh << 32) | SizeLow));
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RenameBufferHeader
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public ushort FileName;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathName(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformation(SafeFileHandle handle, out NativeInformation information);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(SafeFileHandle handle, IntPtr volumeName, uint volumeNameSize,
        out uint serial, out uint maximumComponentLength, out uint flags, StringBuilder fileSystemName, uint fileSystemNameSize);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformation(SafeFileHandle handle, int informationClass, IntPtr information, uint size);
}
