using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace UgreenWeekly
{
    public sealed class Plan
    {
        public int Version;
        public string Source, Destination, SourceId, Marker;
        public int Weekday, Minute;
        public bool IncludeExisting;
        public string[] ProtectedIds, ProtectedPaths;

        internal void Check(bool live = true)
        {
            Guid key;
            if (Version != 1 || ProtectedIds == null || ProtectedPaths == null || !Guid.TryParseExact(Marker, "N", out key) ||
                Weekday < 0 || Weekday > 6 || Minute < 0 || Minute >= 1440 ||
                string.IsNullOrEmpty(SourceId) || string.IsNullOrEmpty(Source) || string.IsNullOrEmpty(Destination) ||
                (live && (Paths.Local(Source) != Source || Paths.Nas(Destination) != Destination)))
                throw new IOException("设置不完整或路径已改变，已停止。请重新核对设置。");
        }

        internal string When
        {
            get { return "每周" + "日一二三四五六"[Weekday] + " " + (Minute / 60).ToString("D2") + ":" + (Minute % 60).ToString("D2"); }
        }
    }

    internal sealed class Item
    {
        internal string Relative, Remote, Hash;
        internal WindowsIO.Info Initial;
    }

    internal sealed class Batch
    {
        internal readonly List<Item> Files = new List<Item>();
        internal int Protected, Skipped, Copied, Existing, Verified, Removed, Failed;
        internal long Bytes;
        internal string Summary()
        {
            return string.Format("待归档 {0}，上传 {1}，已有相同内容 {2}，核对通过 {3}，清理 {4}，原有保护 {5}，跳过 {6}，异常 {7}",
                Files.Count, Copied, Existing, Verified, Removed, Protected, Skipped, Failed);
        }
    }

    internal static class Archive
    {
        internal static string Digest(Stream stream)
        {
            stream.Position = 0;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static string DigestFile(string path)
        {
            using (var stream = File.OpenRead(path)) return Digest(stream);
        }

        // Protect both identities (renames) and relative names (editors that replace files on save).
        internal static Plan Draft(string source, string destination, int day, int minute, bool includeCurrent,
            Plan previous, out Batch preview)
        {
            source = Paths.Local(source);
            destination = Paths.Nas(destination);
            bool keep = previous != null && source.Equals(previous.Source, Paths.CI);
            bool sameTarget = previous != null && destination.Equals(previous.Destination, Paths.CI);
            var plan = new Plan {
                Version = 1, Source = source, Destination = destination, Weekday = day, Minute = minute,
                Marker = sameTarget ? previous.Marker : Guid.NewGuid().ToString("N"),
                IncludeExisting = includeCurrent,
                ProtectedIds = keep && !includeCurrent ? previous.ProtectedIds : new string[0],
                ProtectedPaths = keep && !includeCurrent ? previous.ProtectedPaths : new string[0]
            };
            using (var local = new DirectoryPins(source, false, false))
            using (var nas = new DirectoryPins(destination, true, false))
            {
                plan.SourceId = local.Last.Id;
                if (keep && previous.SourceId != plan.SourceId)
                    throw new IOException("源文件夹身份已改变，请移除原任务后重新配置。");
                if (sameTarget) using (var proof = OpenMarker(plan)) { }
                plan.Check();
                preview = Scan(plan, DateTime.UtcNow, !includeCurrent && (!keep || previous.IncludeExisting), delegate { });
            }
            return plan;
        }

        internal static string MarkerPath(Plan plan)
        {
            return Path.Combine(plan.Destination, ".ugw-" + plan.Marker + ".id");
        }

        internal static void Bind(Plan plan, Plan previous)
        {
            plan.Check();
            using (var local = new DirectoryPins(plan.Source, false, false))
            using (var nas = new DirectoryPins(plan.Destination, true, false))
            {
                CheckRoot(plan, local);
                // Protect files added while the confirmation dialog was open, too.
                if (!plan.IncludeExisting && (previous == null || previous.IncludeExisting ||
                    !plan.Source.Equals(previous.Source, Paths.CI)))
                    Scan(plan, DateTime.UtcNow, true, delegate { });
                if (previous == null || previous.Marker != plan.Marker)
                {
                    string path = MarkerPath(plan);
                    string temp = path + ".partial";
                    byte[] bytes = Encoding.ASCII.GetBytes(plan.Marker);
                    using (var f = CreateRemote(temp))
                    {
                        f.Write(bytes, 0, bytes.Length);
                        f.Flush(true);
                    }
                    File.Move(temp, path);
                }
                using (var proof = OpenMarker(plan)) { }
            }
        }

        private static FileStream OpenMarker(Plan plan)
        {
            var f = WindowsIO.ReadLocked(MarkerPath(plan), true, false);
            try
            {
                if (f.Length != 32) throw new IOException("目标目录标记异常。");
                using (var reader = new StreamReader(f, Encoding.ASCII, false, 128, true))
                    if (reader.ReadToEnd() != plan.Marker) throw new IOException("目标目录标记不匹配。");
                return f;
            }
            catch { f.Dispose(); throw; }
        }

        private static void CheckRoot(Plan p, DirectoryPins root)
        {
            if (root.Last.Id != p.SourceId) throw new IOException("源文件夹已被替换，请重新配置。");
        }

        private static Batch Scan(Plan p, DateTime now, bool baseline, Action<string> log)
        {
            var result = new Batch();
            var protectedIds = new HashSet<string>(p.ProtectedIds, StringComparer.Ordinal);
            var protectedPaths = new HashSet<string>(p.ProtectedPaths, StringComparer.OrdinalIgnoreCase);
            long cutoff = now.AddMinutes(-10).ToFileTimeUtc();
            Walk(p.Source, "", cutoff, baseline, protectedIds, protectedPaths, result, log);
            if (baseline)
            {
                p.ProtectedIds = new string[protectedIds.Count];
                protectedIds.CopyTo(p.ProtectedIds);
                p.ProtectedPaths = new string[protectedPaths.Count];
                protectedPaths.CopyTo(p.ProtectedPaths);
            }
            return result;
        }

        private static void Walk(string directory, string prefix, long cutoff, bool baseline,
            HashSet<string> protectedIds, HashSet<string> protectedPaths, Batch batch, Action<string> log)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                string name = Path.GetFileName(path);
                Paths.ValidateName(name);
                string relative = Path.Combine(prefix, name);
                FileAttributes flags = File.GetAttributes(path);
                if ((flags & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                {
                    if (baseline) protectedPaths.Add(relative);
                    batch.Skipped++;
                    log("跳过链接或离线项  " + relative);
                    continue;
                }
                if ((flags & FileAttributes.Directory) != 0)
                {
                    if (!baseline && ((flags & Paths.ExcludedTree) != 0 || Paths.Temporary(name) || protectedPaths.Contains(relative)))
                    {
                        batch.Skipped++;
                        log("跳过特殊目录  " + relative);
                        continue;
                    }
                    using (WindowsIO.PinFolder(path, false))
                        Walk(path, relative, cutoff, baseline, protectedIds, protectedPaths, batch, log);
                    continue;
                }
                var info = WindowsIO.Stat(path);
                if (baseline)
                {
                    protectedIds.Add(info.StableId);
                    protectedPaths.Add(relative);
                }
                if (protectedIds.Contains(info.StableId) || protectedPaths.Contains(relative)) { batch.Protected++; continue; }
                if (Paths.Temporary(name) || info.Has(Paths.ExcludedFile) || info.Links != 1 ||
                    info.Written > cutoff || info.Created > cutoff)
                {
                    batch.Skipped++;
                    log("暂不处理新近写入、临时或特殊文件  " + relative);
                    continue;
                }
                try
                {
                    using (var stream = WindowsIO.ReadLocked(path, false, false))
                        CheckUnchanged(stream, info);
                }
                catch (IOException ex)
                {
                    batch.Skipped++;
                    log("暂缓  " + relative + "  " + ex.Message);
                    continue;
                }
                batch.Files.Add(new Item { Relative = relative, Initial = info });
                batch.Bytes += info.Length;
            }
        }

        private static void CheckUnchanged(FileStream stream, WindowsIO.Info initial)
        {
            WindowsIO.Info current = WindowsIO.Inspect(stream.SafeFileHandle);
            if (!current.Same(initial)) throw new IOException("源文件被替换或改动，已保留。");
            WindowsIO.CheckSource(stream.SafeFileHandle, current);
        }

        private static FileStream CreateRemote(string path)
        {
            var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                WindowsIO.Block, FileOptions.WriteThrough | FileOptions.SequentialScan);
            try
            {
                WindowsIO.RequireOnlineShare(f.SafeFileHandle);
                return f;
            }
            catch { f.Dispose(); throw; }
        }

        private static bool SameRemote(string path, Item file)
        {
            using (var remote = WindowsIO.ReadLocked(path, true, false))
                return remote.Length == file.Initial.Length && Digest(remote) == file.Hash;
        }

        private static void Transfer(FileStream input, Item file, Batch batch)
        {
            if (File.Exists(file.Remote))
            {
                if (SameRemote(file.Remote, file)) { batch.Existing++; return; }
                string folder = Path.GetDirectoryName(file.Remote);
                string variant = Path.GetFileNameWithoutExtension(file.Remote) + " (" + file.Hash.Substring(0, 12) + ")" +
                    Path.GetExtension(file.Remote);
                file.Remote = Paths.Under(folder, variant);
                if (File.Exists(file.Remote))
                {
                    if (!SameRemote(file.Remote, file)) throw new IOException("同名版本也发生冲突，已保留两端文件。");
                    batch.Existing++;
                    return;
                }
            }
            // Only publish a complete, flushed and re-read copy. Move fails if the name was taken meanwhile.
            if (Directory.Exists(file.Remote)) throw new IOException("目标文件名已被目录占用。");
            string temp = Path.Combine(Path.GetDirectoryName(file.Remote), ".ugw-" + Guid.NewGuid().ToString("N") + ".partial");
            using (var output = CreateRemote(temp))
            {
                input.Position = 0;
                input.CopyTo(output, WindowsIO.Block);
                output.Flush(true);
            }
            if (!SameRemote(temp, file)) throw new IOException("上传临时文件回读不一致，已保留源文件。");
            CheckUnchanged(input, file.Initial);
            File.Move(temp, file.Remote);
            batch.Copied++;
        }

        private static void Stage(Plan plan, Item file, Batch batch)
        {
            string source = Paths.Under(plan.Source, file.Relative);
            file.Remote = Paths.Under(plan.Destination, file.Relative);
            using (var from = new DirectoryPins(Path.GetDirectoryName(source), false, false))
            using (var to = new DirectoryPins(Path.GetDirectoryName(file.Remote), true, true))
            using (var input = WindowsIO.ReadLocked(source, false, false))
            {
                CheckUnchanged(input, file.Initial);
                file.Hash = Digest(input);
                Transfer(input, file, batch);
                CheckUnchanged(input, file.Initial);
                batch.Verified++;
            }
        }

        private static void CleanOne(Plan plan, Item file, FileStream proof)
        {
            string source = Paths.Under(plan.Source, file.Relative);
            using (var from = new DirectoryPins(Path.GetDirectoryName(source), false, false))
            using (var to = new DirectoryPins(Path.GetDirectoryName(file.Remote), true, false))
            using (var target = WindowsIO.ReadLocked(file.Remote, true, false))
            using (var input = WindowsIO.ReadLocked(source, false, true))
            {
                CheckUnchanged(input, file.Initial);
                if (target.Length != file.Initial.Length || Digest(input) != file.Hash || Digest(target) != file.Hash)
                    throw new IOException("清理前两端内容未通过校验。");
                WindowsIO.RequireOnlineShare(proof.SafeFileHandle);
                WindowsIO.RequireOnlineShare(target.SafeFileHandle);
                CheckUnchanged(input, file.Initial);
                WindowsIO.RemoveExact(input.SafeFileHandle);
            }
        }

        internal static Batch Run(Plan plan, DateTime now, Action<string> log)
        {
            plan.Check();
            using (var source = new DirectoryPins(plan.Source, false, false))
            using (var target = new DirectoryPins(plan.Destination, true, false))
            using (var proof = OpenMarker(plan))
            {
                CheckRoot(plan, source);
                Batch batch = Scan(plan, now, false, log);
                log("扫描完成  " + batch.Files.Count + " 个候选文件");
                foreach (var file in batch.Files)
                {
                    try
                    {
                        Stage(plan, file, batch);
                        log("已核对  " + file.Relative + " → " + file.Remote + "  SHA256 " + file.Hash);
                    }
                    catch (Exception ex)
                    {
                        batch.Failed++;
                        log("上传或核对失败，整批暂不清理  " + file.Relative + "  " + ex.Message);
                        return batch;
                    }
                }
                log("上传阶段完成，开始逐一复核");
                foreach (var file in batch.Files)
                {
                    try
                    {
                        CleanOne(plan, file, proof);
                        batch.Removed++;
                        log("已清理  " + file.Relative);
                    }
                    catch (Exception ex)
                    {
                        batch.Failed++;
                        log("停止清理，保留未处理文件  " + file.Relative + "  " + ex.Message);
                        break;
                    }
                }
                return batch;
            }
        }
    }
}
