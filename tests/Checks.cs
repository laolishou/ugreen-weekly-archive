// Windows integration tests. Compile with ARCHIVE_TEST; never register or enable a task.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UgreenWeekly;

internal static class Checks
{
    private static int count;
    private static string home, nas, src, dest;
    private static readonly DateTime Later = DateTime.UtcNow.AddHours(2);
    private static readonly Action<string> Quiet = delegate { };

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool CreateHardLinkW(string link, string original, IntPtr security);

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("OK " + (++count).ToString("D2") + "  " + message);
    }

    private static void Reject(Action operation, string message)
    {
        try { operation(); }
        catch (IOException) { Assert(true, message); return; }
        throw new Exception("Expected refusal: " + message);
    }

    private static string Put(string parent, string rel, string content)
    {
        string file = Path.Combine(parent, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, content, new UTF8Encoding(false));
        return file;
    }

    private static void Pair()
    {
        string key = Guid.NewGuid().ToString("N");
        src = Path.Combine(home, key, "待归档");
        dest = Path.Combine(nas, key, "NAS");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(Path.Combine(home, key, "NAS"));
    }

    private static Plan Draft()
    {
        Batch preview;
        return Archive.Draft(src, dest, 0, 1320, false, null, out preview);
    }

    private static Plan Fresh()
    {
        Pair();
        Plan p = Draft();
        Archive.Bind(p, null);
        return p;
    }

    private static void CheckLocal(string skill)
    {
        string user = Path.Combine(home, "Mock Codex");
        string folder = Installer.Install(skill, user);
        Environment.SetEnvironmentVariable("CODEX_HOME", user);
        Reject(delegate { Paths.Local(folder); }, "reject installed Skill as source");
        Assert(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == Installer.Files.Length &&
               Installer.Install(skill, user) == folder, "installation into an empty home and repeat install");
        string custom = Put(folder, "SKILL.md", "locally customized");
        Reject(delegate { Installer.Install(skill, user); }, "refuse to overwrite a customized Skill");
        Assert(File.ReadAllText(custom) == "locally customized", "existing installation unchanged");
        Pair();
        Reject(delegate { Paths.Local(Path.GetPathRoot(src)); }, "reject volume root");
        Reject(delegate { Paths.Nas(src); }, "reject local sync cache");
        Reject(delegate { Paths.Nas(@"\\server\share\..\other"); }, "reject traversal");
        Reject(delegate { Paths.Under(src, @"C:\escape"); }, "reject absolute child");
        Reject(delegate { Paths.Under(src, @"sub\file:stream"); }, "reject NTFS stream path");
        Reject(delegate { Paths.Local(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)); }, "reject profile root");
        dynamic service = Schedule.Connect();
        var clock = new DateTime(2026, 12, 27, 22, 0, 0);
        for (int day = 0; day < 7; day++)
        {
            var p = new Plan { Weekday = day, Minute = 1320 };
            DateTime start = Schedule.Next(p, clock);
            dynamic d = Schedule.Build(service, p, "input", @"C:\Program Name\每周.exe", clock);
            dynamic reread = service.NewTask(0);
            reread.XmlText = d.XmlText;
            Schedule.CheckDefinition(reread, @"C:\Program Name\每周.exe", "input", p);
            Assert((int)start.DayOfWeek == day && start == clock.AddDays(day == 0 ? 7 : day)
                && reread.Settings.StartWhenAvailable && reread.Settings.MultipleInstances == 2,
                "weekly XML round trip and catch-up, day " + day);
        }
        Assert(Schedule.Next(new Plan { Weekday=0, Minute=1321 }, clock) == clock.AddMinutes(1),
            "later on the same day");
    }

    private static void CheckTransfer()
    {
        Pair();
        string old = Put(src, "旧.txt", "untouched");
        Plan p = Draft();
        Assert(Directory.GetFiles(dest).Length == 0 && File.Exists(old), "preview has no write side effects");
        string between = Put(src, "during-preview", "also old");
        Archive.Bind(p, null);
        File.AppendAllText(old, " edited");
        string bytesPath = Path.Combine(src, @"分组 A\中文 & 100% #1.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(bytesPath));
        byte[] bytes = new byte[3 * 1024 * 1024 + 239];
        new Random(42).NextBytes(bytes);
        File.WriteAllBytes(bytesPath, bytes);
        string expected = Archive.DigestFile(bytesPath);
        string small = Put(src, "zero.dat", "");
        File.SetLastWriteTimeUtc(small, DateTime.UtcNow.AddYears(-2));
        Batch now = Archive.Run(p, DateTime.UtcNow, Quiet);
        Assert(now.Removed == 0 && now.Skipped == 2, "defer recent files including copied old timestamps");
        byte[] saved = Store.Serialize(p);
        string digest;
        using (var ms = new MemoryStream(saved)) digest = Archive.Digest(ms);
        Plan parsed = Store.Parse(saved, digest);
        Assert(parsed.ProtectedIds.Length == 2 && parsed.Marker == p.Marker, "persist snapshot and directory marker");
        saved[0] ^= 1;
        Reject(delegate { Store.Parse(saved, digest); }, "reject damaged settings before any operation");
        Batch b = Archive.Run(parsed, Later, Quiet);
        Assert(b.Copied == 2 && b.Verified == 2 && b.Removed == 2 && b.Failed == 0,
            "two real SMB uploads and verified removals");
        Assert(Archive.DigestFile(Path.Combine(dest, @"分组 A\中文 & 100% #1.bin")) == expected &&
            !File.Exists(bytesPath) && File.Exists(Path.Combine(dest, "zero.dat")) && !File.Exists(small),
            "binary, zero-length, Unicode names and nested folders");
        Assert(File.Exists(old) && File.Exists(between) && b.Protected == 2, "pre-activation files survive changes");
        Assert(Archive.Run(p, Later, Quiet).Files.Count == 0, "unchanged weekly rerun is empty");
        string same = Put(src, "zero.dat", "");
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Existing == 1 && b.Copied == 0 && b.Removed == 1 && !File.Exists(same),
            "identical destination verified without duplicate copy");
        Put(src, "zero.dat", "version 2");
        b = Archive.Run(p, Later, Quiet);
        var files = Directory.GetFiles(dest, "zero*.dat");
        Assert(files.Length == 2 && File.ReadAllText(Path.Combine(dest, "zero.dat")) == "" && b.Removed == 1,
            "different content never overwrites destination");
        Put(src, "zero.dat", "version 2");
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Existing == 1 && Directory.GetFiles(dest, "zero*.dat").Length == 2, "version reuse after retry");
        Batch preview;
        var adjusted = Archive.Draft(src, dest, 5, 722, false, p, out preview);
        Assert(adjusted.ProtectedIds.Length == 2 && adjusted.Marker == p.Marker, "editing time keeps baseline");
        var opt = Archive.Draft(src, dest, 5, 722, true, p, out preview);
        Assert(opt.ProtectedIds.Length == 0 && opt.IncludeExisting, "explicit opt-in includes older files");
        var again = Archive.Draft(src, dest, 5, 722, false, opt, out preview);
        Assert(again.ProtectedIds.Length == 2, "re-enable protection after opt-in");
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-33));
        string renamed = old + ".renamed";
        File.Move(old, renamed);
        File.Replace(Put(src, "atomic-save", "saved again"), between, null);
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Protected == 2 && b.Removed == 0 && File.Exists(renamed) && File.Exists(between),
            "baseline survives creation-time changes, renames and atomic saves");
    }

    private static void CheckSafety()
    {
        Plan p = Fresh();
        string a = Put(src, "video.mp4", "same size");
        Batch b = Archive.Run(p, Later, delegate(string message) {
            if (message.StartsWith("上传阶段完成")) File.WriteAllText(Path.Combine(dest, "video.mp4"), "different");
        });
        Assert(b.Failed == 1 && b.Removed == 0 && File.Exists(a), "same-size corruption blocks cleanup");
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Removed == 1 && Directory.GetFiles(dest, "video*.mp4").Length == 2,
            "safe recovery keeps the corrupt remote file separate");
        p = Fresh();
        a = Put(src, "report.txt", "original");
        b = Archive.Run(p, Later, delegate(string message) {
            if (message.StartsWith("上传阶段完成"))
            {
                File.Move(a, a + ".previous");
                File.WriteAllText(a, "new file");
            }
        });
        Assert(b.Failed == 1 && File.ReadAllText(a) == "new file" && File.Exists(a + ".previous"),
            "replacement between upload and removal retained");
        p = Fresh();
        a = Put(src, "file.bin", "good");
        b = Archive.Run(p, Later, delegate(string message) {
            if (message.StartsWith("上传阶段完成")) File.Move(Path.Combine(dest, "file.bin"), Path.Combine(dest, "missing.bin"));
        });
        Assert(b.Failed == 1 && File.Exists(a), "destination loss before cleanup preserves source");
        p = Fresh();
        a = Put(src, "first.txt", "first");
        string second = Put(src, "second.txt", "second");
        Directory.CreateDirectory(Path.Combine(dest, "second.txt"));
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Failed == 1 && b.Removed == 0 && File.Exists(a) && File.Exists(second),
            "one blocked upload retains entire source batch");
        Assert(Directory.GetFiles(dest, "*.partial").Length == 0, "directory conflict leaves no upload debris");
        Directory.Move(Path.Combine(dest, "second.txt"), Path.Combine(dest, "different-folder"));
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Failed == 0 && b.Removed == 2, "pending files handled on the next run");
        p = Fresh();
        a = Put(src, "keep.bin", "source");
        string mark = Archive.MarkerPath(p);
        File.WriteAllText(mark, new string('x', 32));
        Reject(delegate { Archive.Run(p, Later, Quiet); }, "replaced target marker");
        File.Move(mark, mark + ".missing");
        Reject(delegate { Archive.Run(p, Later, Quiet); }, "missing marker");
        Assert(File.Exists(a), "untrusted destination keeps the original");
        p = Fresh();
        Directory.Move(src, src + ".original");
        Directory.CreateDirectory(src);
        a = Put(src, "unrelated.bin", "unrelated");
        Reject(delegate { Archive.Run(p, Later, Quiet); }, "replaced source directory");
        Assert(File.Exists(a), "new folder never implicitly adopted");
        p = Fresh();
        a = Put(src, "locked.txt", "a");
        using (var writer = File.Open(a, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            b = Archive.Run(p, Later, Quiet);
            Assert(b.Removed == 0 && File.Exists(a) && b.Skipped == 1, "active writer is not disturbed");
        }
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Removed == 1, "closed file retried");
        p = Fresh();
        a = Put(src, "reader.txt", "open");
        Put(src, "ready.txt", "ready");
        using (var reader = File.OpenRead(a))
        {
            b = Archive.Run(p, Later, Quiet);
            Assert(b.Skipped == 1 && b.Removed == 1 && File.Exists(a), "a reader does not block unrelated uploads");
        }
        p = Fresh();
        a = Put(src, "locked-at-cleanup.txt", "in use");
        FileStream busy = null;
        try
        {
            b = Archive.Run(p, Later, delegate(string message) {
                if (message.StartsWith("上传阶段完成")) busy = File.OpenRead(a);
            });
            Assert(b.Failed == 1 && b.Removed == 0 && File.Exists(a), "new reader before cleanup blocks deletion");
        }
        finally { if (busy != null) busy.Dispose(); }
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Existing == 1 && b.Removed == 1, "retry verifies the previously uploaded file");
        p = Fresh();
        Put(src, "file.part", "temporary");
        Put(src, "~$draft.xlsx", "temporary");
        string stream = Put(src, "extra.txt", "ordinary");
        using (var ads = CreateFileW(stream + ":extra", 0x40000000, 0, IntPtr.Zero, 1, 0, IntPtr.Zero))
        {
            if (ads.IsInvalid) throw new IOException("Cannot prepare ADS test");
        }
        string original = Put(src, "hardlink.bin", "linked");
        if (!CreateHardLinkW(Path.Combine(src, "hardlink-2.bin"), original, IntPtr.Zero))
            throw new IOException("Cannot create test hardlink");
        string hidden = Put(src, "hidden.txt", "hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        b = Archive.Run(p, Later, Quiet);
        Assert(b.Skipped == 6 && b.Removed == 0 && Directory.GetFiles(src).Length == 6,
            "special streams, hardlinks, hidden and temporary files stay local");
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access,
        uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    public static int Main(string[] args)
    {
        try
        {
            string root = Path.GetFullPath(Path.GetTempPath());
            if (root.Length < 3 || root[1] != ':') throw new IOException("Local NTFS TEMP required.");
            home = Path.Combine(root, "ugw-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(home);
            nas = @"\\localhost\" + home[0] + "$" + home.Substring(2);
            CheckLocal(Path.GetFullPath(args[0]));
            if (args.Length > 1 && args[1] == "--smb")
            {
                if (!Directory.Exists(nas)) throw new IOException("Local SMB admin share unavailable. Do not enable a share just for this test.");
                Reject(delegate { Draft(); }, "production guard blocks localhost SMB");
                WindowsIO.TestLoopback = true;
                CheckTransfer();
                CheckSafety();
            }
            Console.WriteLine("PASS " + count + " checks. No scheduled task registered.");
            Console.WriteLine("Disposable test files: " + home);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
