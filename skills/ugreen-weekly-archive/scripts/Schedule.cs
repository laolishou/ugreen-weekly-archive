using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Serialization;

namespace UgreenWeekly
{
    internal static class Store
    {
        internal static readonly string Home = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UgreenWeeklyArchive");
        internal static string Logs { get { return Path.Combine(Home, "logs"); } }
        internal static string Runner { get { return Assembly.GetExecutingAssembly().Location; } }

        internal static FileStream Enter()
        {
            Directory.CreateDirectory(Home);
            try { return File.Open(Path.Combine(Home, "run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new IOException("正在归档或更新设置，请稍后重试。"); }
        }

        internal static byte[] Serialize(Plan p)
        {
            p.Check();
            using (var ms = new MemoryStream())
            {
                new XmlSerializer(typeof(Plan)).Serialize(ms, p);
                return ms.ToArray();
            }
        }

        internal static Plan Parse(byte[] bytes, string expected)
        {
            using (var ms = new MemoryStream(bytes))
            {
                if (Archive.Digest(ms) != expected) throw new IOException("设置文件校验失败。");
                ms.Position = 0;
                var opts = new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit };
                using (var reader = XmlReader.Create(ms, opts))
                {
                    var p = (Plan)new XmlSerializer(typeof(Plan)).Deserialize(reader);
                    p.Check(false);
                    return p;
                }
            }
        }

        internal static string Save(string extension, byte[] bytes)
        {
            string hash;
            using (var ms = new MemoryStream(bytes)) hash = Archive.Digest(ms);
            string path = Path.Combine(Home, hash + extension);
            if (!File.Exists(path))
            {
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                File.Move(temp, path);
            }
            if (Archive.DigestFile(path) != hash) throw new IOException("本机保存校验未通过。");
            return path;
        }

        internal static void Log(string message)
        {
            Directory.CreateDirectory(Logs);
            DateTime now = DateTime.Now;
            string name = now.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".log";
            string line = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " +
                message.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine;
            File.AppendAllText(Path.Combine(Logs, name), line, Encoding.UTF8);
        }
    }

    internal sealed class Current
    {
        internal Plan Plan;
        internal string Key, Exe;
        internal bool Enabled;
        internal string Signature { get { return Key + "|" + Exe + "|" + Enabled; } }
    }

    internal static class Schedule
    {
        private const string Owner = "UgreenWeeklyArchive/v1";
        private const string ArgPrefix = "--weekly ";
        private static string Sid { get { return WindowsIdentity.GetCurrent().User.Value; } }
        internal static string Name { get { return "UgreenWeeklyArchive-" + Sid; } }

        internal static dynamic Connect()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service;
        }

        internal static DateTime Next(Plan plan, DateTime local)
        {
            var start = local.Date.AddDays((plan.Weekday + 7 - (int)local.DayOfWeek) % 7).AddMinutes(plan.Minute);
            return start > local ? start : start.AddDays(7);
        }

        // Build an in-memory Task Scheduler definition. Only Enable() registers a task.
        internal static dynamic Build(dynamic service, Plan plan, string key, string exe, DateTime local)
        {
            dynamic definition = service.NewTask(0);
            definition.RegistrationInfo.Description = "绿联云每周归档 · " + plan.When + " · 回读校验后清理";
            definition.RegistrationInfo.Source = Owner;
            definition.Principal.UserId = Sid;
            definition.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
            definition.Principal.RunLevel = 0;
            definition.Settings.Enabled = true;
            definition.Settings.StartWhenAvailable = true;
            definition.Settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.ExecutionTimeLimit = "PT48H";
            dynamic trigger = definition.Triggers.Create(3); // TASK_TRIGGER_WEEKLY
            trigger.StartBoundary = Next(plan, local).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            trigger.DaysOfWeek = (short)(1 << plan.Weekday);
            trigger.WeeksInterval = (short)1;
            trigger.Enabled = true;
            dynamic action = definition.Actions.Create(0);
            action.Path = exe;
            action.WorkingDirectory = Store.Home;
            action.Arguments = ArgPrefix + key;
            return definition;
        }

        private static dynamic Find(dynamic root)
        {
            try { return root.GetTask(Name); }
            catch (COMException ex)
            {
                if (ex.ErrorCode == unchecked((int)0x80070002)) return null;
                throw;
            }
            catch (FileNotFoundException) { return null; }
        }

        internal static void CheckDefinition(dynamic def, string exe, string key, Plan p)
        {
            if (def.RegistrationInfo.Source != Owner || def.Actions.Count != 1 || def.Triggers.Count != 1 ||
                def.Actions[1].Type != 0 || def.Triggers[1].Type != 3 ||
                def.Actions[1].Path != exe || def.Actions[1].Arguments != ArgPrefix + key ||
                def.Triggers[1].DaysOfWeek != (1 << p.Weekday) || def.Triggers[1].WeeksInterval != 1 ||
                def.Principal.RunLevel != 0 || def.Principal.LogonType != 3 || !def.Triggers[1].Enabled)
                throw new IOException("同名任务或执行参数不匹配，未覆盖。");
            DateTime start = DateTime.Parse((string)def.Triggers[1].StartBoundary, CultureInfo.InvariantCulture);
            if (start.Hour * 60 + start.Minute != p.Minute)
                throw new IOException("计划时间与设置不符，已停止。");
        }

        private static Current Inspect(dynamic task)
        {
            if (task == null) return null;
            dynamic def = task.Definition;
            if (def.RegistrationInfo.Source != Owner || def.Actions.Count != 1 || def.Actions[1].Type != 0)
                throw new IOException("存在并非本工具创建的同名任务。");
            string exe = def.Actions[1].Path;
            string args = def.Actions[1].Arguments;
            if (!Regex.IsMatch(args, @"\A--weekly [a-f0-9]{64}\z") ||
                !string.Equals(Path.GetDirectoryName(exe), Store.Home, Paths.CI) ||
                !Regex.IsMatch(Path.GetFileName(exe), @"\A[a-f0-9]{64}\.exe\z"))
                throw new IOException("计划执行路径异常，已停止。");
            string key = args.Substring(ArgPrefix.Length);
            Plan p = Store.Parse(File.ReadAllBytes(Path.Combine(Store.Home, key + ".xml")), key);
            CheckDefinition(def, exe, key, p);
            if (Archive.DigestFile(exe) != Path.GetFileNameWithoutExtension(exe))
                throw new IOException("计划程序校验未通过。");
            return new Current { Plan = p, Key = key, Exe = exe, Enabled = task.Enabled };
        }

        internal static Current Read()
        {
            dynamic service = Connect();
            return Inspect(Find(service.GetFolder(@"\")));
        }

        private static void Compare(Current before, Current actual)
        {
            if ((before == null ? null : before.Signature) != (actual == null ? null : actual.Signature))
                throw new IOException("计划已在另一窗口更改，请重开设置。");
        }

        internal static Current Enable(Plan p, Current previous)
        {
            using (Store.Enter())
            {
                dynamic service = Connect();
                dynamic root = service.GetFolder(@"\");
                Compare(previous, Inspect(Find(root)));
                Archive.Bind(p, previous == null ? null : previous.Plan);
                string exe = Store.Save(".exe", File.ReadAllBytes(Store.Runner));
                string key = Path.GetFileNameWithoutExtension(Store.Save(".xml", Store.Serialize(p)));
                dynamic def = Build(service, p, key, exe, DateTime.Now);
                CheckDefinition(def, exe, key, p);
                int mode = previous == null ? 2 : 4; // create or update, never replace an unrelated task
                root.RegisterTaskDefinition(Name, def, mode, Sid, null, 3, null);
                Current saved = Inspect(Find(root));
                if (saved == null || saved.Key != key || !saved.Enabled || saved.Exe != exe)
                    throw new IOException("计划已提交但回读异常，请检查 Windows 任务计划程序。");
                Store.Log("启用  " + p.When + "  " + p.Source + " → " + p.Destination);
                return saved;
            }
        }

        internal static Current Stop(Current previous, bool remove)
        {
            using (Store.Enter())
            {
                dynamic root = Connect().GetFolder(@"\");
                dynamic task = Find(root);
                Compare(previous, Inspect(task));
                if (task == null) return null;
                if (remove) root.DeleteTask(Name, 0);
                else task.Enabled = false;
                Current after = Inspect(Find(root));
                if (remove ? after != null : after == null || after.Enabled)
                    throw new IOException("没有成功停用任务，请检查 Windows 任务计划程序。");
                Store.Log(remove ? "移除计划" : "暂停计划");
                return after;
            }
        }

        internal static int Run(string key)
        {
            try
            {
                using (Store.Enter())
                {
                    Current item = Read();
                    if (item == null || !item.Enabled || item.Key != key || !Store.Runner.Equals(item.Exe, Paths.CI))
                        throw new IOException("未启用此版本的归档计划。");
                    Store.Log("开始  " + item.Plan.Source + " → " + item.Plan.Destination);
                    Batch b = Archive.Run(item.Plan, DateTime.UtcNow, Store.Log);
                    Store.Log("结束  " + b.Summary());
                    return b.Failed == 0 ? 0 : 1;
                }
            }
            catch (Exception ex)
            {
                try { Store.Log("已停止  " + ex.Message); } catch { }
                return 2;
            }
        }
    }
}
