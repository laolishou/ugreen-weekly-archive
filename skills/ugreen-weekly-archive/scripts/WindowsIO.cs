using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace UgreenWeekly
{
    // File operations use real handles. No wildcard or recursive delete operation is used.
    internal static class WindowsIO
    {
        private const uint ReadAttributes = 0x80, Read = 0x80000000, Delete = 0x10000;
        private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        private const uint SequentialScan = 0x08000000;
        private const int StreamInfo = 7, RemoteProtocolInfo = 13, DispositionInfo = 4;
        private const int Smb = 0x00020000, Loopback = 1, Offline = 2;
        internal const int Block = 1024 * 1024;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Info
        {
            internal uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh;
            internal uint WrittenLow, WrittenHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
            internal long Length { get { return ((long)SizeHigh << 32) | SizeLow; } }
            internal long Created { get { return ((long)CreatedHigh << 32) | CreatedLow; } }
            internal long Written { get { return ((long)WrittenHigh << 32) | WrittenLow; } }
            internal string StableId
            {
                get
                {
                    if ((IndexHigh | IndexLow) == 0) throw new IOException("文件系统未返回有效文件编号。");
                    return Volume.ToString("X8") + IndexHigh.ToString("X8") + IndexLow.ToString("X8");
                }
            }
            internal string Id { get { return StableId + Created.ToString("X16"); } }
            internal bool Same(Info other)
            {
                return Id == other.Id && Written == other.Written && Length == other.Length;
            }
            internal bool Has(FileAttributes flags) { return ((FileAttributes)Attributes & flags) != 0; }
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, [Out] byte[] data, int length);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref int data, int length);
        [DllImport("mpr.dll", CharSet=CharSet.Unicode)]
        private static extern int WNetGetConnectionW(string localName, StringBuilder remoteName, ref int length);

        private static IOException Failure(string action)
        {
            int code = Marshal.GetLastWin32Error();
            return new IOException(action + " · " + new Win32Exception(code).Message + " (" + code + ")");
        }

        internal static string ExpandShare(string path)
        {
            if (!Regex.IsMatch(path, @"^[A-Za-z]:\\")) return path;
            int length = 32768;
            var remote = new StringBuilder(length);
            int err = WNetGetConnectionW(path.Substring(0, 2), remote, ref length);
            if (err != 0) throw new IOException("目标要选绿联 NAS 网络共享或已映射的网络盘，不能选本地同步缓存。");
            return remote.ToString().TrimEnd('\\') + path.Substring(2);
        }

        internal static Info Inspect(SafeFileHandle h)
        {
            Info info;
            if (!GetFileInformationByHandle(h, out info)) throw Failure("无法核对文件身份");
            if (info.Has(FileAttributes.ReparsePoint | FileAttributes.Offline))
                throw new IOException("已拦截链接、重解析点或离线文件。");
            return info;
        }

#if ARCHIVE_TEST
        // Only the separately compiled integration test may use a Windows loopback SMB share.
        internal static bool TestLoopback;
#endif
        internal static void RequireOnlineShare(SafeFileHandle h)
        {
            var data = new byte[256];
            if (!GetFileInformationByHandleEx(h, RemoteProtocolInfo, data, data.Length))
                throw Failure("无法确认在线 SMB 连接");
            int flags = BitConverter.ToInt32(data, 16);
            if (BitConverter.ToInt32(data, 4) != Smb || (flags & Offline) != 0)
                throw new IOException("目标不是在线 SMB 共享，已停止。");
#if ARCHIVE_TEST
            if (TestLoopback) return;
#endif
            if ((flags & Loopback) != 0)
                throw new IOException("目标指向本机，请选择绿联 NAS 共享。");
        }

        private static SafeFileHandle Open(string path, uint access, FileShare share, uint flags)
        {
            var h = CreateFileW(path, access, share, IntPtr.Zero, 3, flags | OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid)
            {
                var error = Failure("无法打开 " + path);
                h.Dispose();
                throw error;
            }
            return h;
        }

        internal static Info Stat(string path)
        {
            using (var h = Open(path, ReadAttributes, FileShare.ReadWrite | FileShare.Delete, BackupSemantics))
                return Inspect(h);
        }

        internal static SafeFileHandle PinFolder(string path, bool remote)
        {
            var h = Open(path, ReadAttributes, FileShare.ReadWrite, BackupSemantics);
            try
            {
                if (!Inspect(h).Has(FileAttributes.Directory)) throw new IOException("目录路径被文件占用。");
                if (remote) RequireOnlineShare(h);
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        internal static FileStream ReadLocked(string path, bool remote, bool forRemoval)
        {
            // Local cleanup denies other readers/writers and keeps DELETE access on this exact handle.
            var h = Open(path, Read | (forRemoval ? Delete : 0),
                remote ? FileShare.Read : FileShare.None, SequentialScan);
            try
            {
                Info meta = Inspect(h);
                if (meta.Has(FileAttributes.Directory)) throw new IOException("目标不是普通文件。");
                if (remote) RequireOnlineShare(h);
                else CheckSource(h, meta);
                return new FileStream(h, FileAccess.Read, Block, false);
            }
            catch { h.Dispose(); throw; }
        }

        internal static void CheckSource(SafeFileHandle h, Info meta)
        {
            if (meta.Links != 1 || meta.Has(Paths.ExcludedFile))
                throw new IOException("已保留硬链接、只读或特殊文件。");
            // Do not silently discard alternate NTFS streams when moving to a NAS.
            var bytes = new byte[4096];
            if (!GetFileInformationByHandleEx(h, StreamInfo, bytes, bytes.Length))
                throw Failure("无法核对附加数据流");
            if (BitConverter.ToInt32(bytes, 0) != 0 || BitConverter.ToInt32(bytes, 4) != 14 ||
                Encoding.Unicode.GetString(bytes, 24, 14) != "::$DATA")
                throw new IOException("文件含有附加数据流，已保留。");
        }

        internal static void RemoveExact(SafeFileHandle h)
        {
            int remove = 1;
            if (!SetFileInformationByHandle(h, DispositionInfo, ref remove, 4))
                throw Failure("未能移除已核对的文件");
        }
    }

    internal static class Paths
    {
        internal const FileAttributes ExcludedTree = FileAttributes.ReparsePoint | FileAttributes.Hidden |
            FileAttributes.System | FileAttributes.Offline;
        internal const FileAttributes ExcludedFile = ExcludedTree | FileAttributes.Temporary |
            FileAttributes.ReadOnly | FileAttributes.Encrypted | FileAttributes.Directory;
        internal static readonly StringComparison CI = StringComparison.OrdinalIgnoreCase;

        internal static void ValidateName(string component)
        {
            if (string.IsNullOrWhiteSpace(component) || component.EndsWith(".") || component.EndsWith(" ") ||
                component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(component, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
                throw new IOException("不安全或不兼容的名称 " + component);
        }

        private static string Clean(string value)
        {
            string s = (value ?? "").Trim().Trim('"').Replace('/', '\\');
            if (s.StartsWith(@"\\?\", CI) || s.StartsWith(@"\\.\", CI) || s.Contains("\0"))
                throw new IOException("不支持设备名称或特殊路径。");
            return s;
        }

        internal static string Nas(string value)
        {
            string path = WindowsIO.ExpandShare(Clean(value)).TrimEnd('\\');
            if (!path.StartsWith(@"\\", CI))
                throw new IOException(@"请填入共享路径，例如 \\NAS\共享\每周归档。");
            string[] parts = path.Substring(2).Split('\\');
            if (parts.Length < 2) throw new IOException("请指定共享文件夹。");
            foreach (var part in parts) ValidateName(part);
            return Path.GetFullPath(path).TrimEnd('\\');
        }

        internal static bool Contains(string root, string path)
        {
            return path.Equals(root, CI) || path.StartsWith(root.TrimEnd('\\') + "\\", CI);
        }

        internal static string Local(string value)
        {
            string path = Clean(value);
            if (!Regex.IsMatch(path, @"^[A-Za-z]:\\") || path.Length <= 3)
                throw new IOException("请选择本机磁盘上的专用子文件夹。");
            path = path.TrimEnd('\\');
            foreach (var part in path.Substring(3).Split('\\')) ValidateName(part);
            path = Path.GetFullPath(path);
            var drive = new DriveInfo(path.Substring(0, 1));
            if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", CI))
                throw new IOException("源目录须位于本地固定 NTFS 磁盘。");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string executable = typeof(Paths).Assembly.Location;
            string installed = Path.Combine(Installer.CodexHome, "skills", Installer.Name);
            string working = Environment.CurrentDirectory;
            if (Contains(path, installed) || Contains(installed, path) ||
                (File.Exists(Path.Combine(working, "SKILL.md")) && (Contains(working, path) || Contains(path, working))))
                throw new IOException("不能选择 Skill 目录或包含它的目录。");
            if (Contains(path, profile) || Contains(path, executable) || Contains(path, Store.Home) ||
                Contains(Store.Home, path)) throw new IOException("源文件夹不能包含用户主目录、工具或其配置。");
            foreach (var kind in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
            {
                var folder = Environment.GetFolderPath(kind);
                if (folder.Length > 0 && Contains(folder, path)) throw new IOException("不能选择系统或程序目录。");
            }
            return path;
        }

        internal static string Under(string root, string relative)
        {
            foreach (var part in relative.Split('\\')) ValidateName(part);
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (!Contains(root, path) || path.Equals(root, CI)) throw new IOException("文件不在指定目录中。");
            return path;
        }

        internal static bool Temporary(string name)
        {
            if (name.StartsWith("~$") || name.StartsWith(".ugw-", CI) ||
                name.Equals("desktop.ini", CI) || name.Equals("thumbs.db", CI)) return true;
            return Regex.IsMatch(name, @"\.(tmp|temp|crdownload|part|partial|download|opdownload|filepart|xltd|aria2|bc!)$",
                RegexOptions.IgnoreCase);
        }
    }

    // Pin the whole path without FILE_SHARE_DELETE so parents cannot be swapped for links.
    internal sealed class DirectoryPins : IDisposable
    {
        private readonly Stack<SafeFileHandle> handles = new Stack<SafeFileHandle>();
        internal WindowsIO.Info Last { get { return WindowsIO.Inspect(handles.Peek()); } }

        internal DirectoryPins(string path, bool remote, bool createChildren)
        {
            try
            {
                string current = Path.GetPathRoot(path);
                if (remote) handles.Push(WindowsIO.PinFolder(current, true));
                foreach (string name in path.Substring(current.Length).Split(new[]{'\\'}, StringSplitOptions.RemoveEmptyEntries))
                {
                    Paths.ValidateName(name);
                    current = Path.Combine(current, name);
                    if (createChildren && remote && !Directory.Exists(current)) Directory.CreateDirectory(current);
                    handles.Push(WindowsIO.PinFolder(current, remote));
                }
                if (handles.Count == 0) throw new IOException("不能使用磁盘根目录。");
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            while (handles.Count > 0) handles.Pop().Dispose();
        }
    }
}
