using System;
using System.IO;
using System.Windows.Forms;

namespace UgreenWeekly
{
    internal static class Installer
    {
        internal const string Name = "ugreen-weekly-archive";
        internal static string CodexHome
        {
            get
            {
                string home = Environment.GetEnvironmentVariable("CODEX_HOME");
                return string.IsNullOrWhiteSpace(home)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
                    : Path.GetFullPath(home);
            }
        }
        internal static readonly string[] Files = {
            "SKILL.md", @"agents\openai.yaml", "Start.cmd", @"scripts\Installer.cs",
            @"scripts\WindowsIO.cs", @"scripts\Archive.cs", @"scripts\Schedule.cs", @"scripts\Window.cs"
        };

        internal static string Install(string source, string home)
        {
            if (string.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home))
                throw new IOException("请使用完整的 Codex 配置路径。");
            string parent = Path.Combine(Path.GetFullPath(home), "skills");
            string target = Path.Combine(parent, Name);
            foreach (string rel in Files)
            {
                string file = Path.Combine(source, rel);
                if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("安装包不完整，请先解压整个压缩包。" + Environment.NewLine + rel);
            }
            bool exists = Directory.Exists(target);
            string staging = exists ? target : Path.Combine(parent, ".ugw-install-" + Guid.NewGuid().ToString("N"));
            if (!exists)
            {
                Directory.CreateDirectory(Path.Combine(staging, "agents"));
                Directory.CreateDirectory(Path.Combine(staging, "scripts"));
            }
            foreach (string rel in Files)
            {
                string from = Path.Combine(source, rel), to = Path.Combine(staging, rel);
                if (!exists) File.Copy(from, to, false);
                if (!File.Exists(to) || Archive.DigestFile(to) != Archive.DigestFile(from))
                    throw new IOException(exists ? "已有不同版本，未覆盖。请先备份并移走原技能目录。\n" + target :
                        "安装文件校验失败。请重新下载完整安装包。");
            }
            if (!exists) Directory.Move(staging, target);
            return target;
        }

        internal static bool Prompt()
        {
            const string title = "安装绿联云每周归档 Skill";
            try
            {
                string home = CodexHome;
                string target = Path.Combine(home, "skills", Name);
                if (MessageBox.Show("将 Skill 安装到\n" + target + "\n\n完成后打开设置窗口。安装本身不会启用计划或清理文件。\n确认安装？",
                    title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return false;
                Install(Environment.CurrentDirectory, home);
                MessageBox.Show("Skill 已安装。重启 Codex 后可以调用。\n接下来选择文件夹和每周时间，确认后才会执行计划。",
                    title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
    }
}
