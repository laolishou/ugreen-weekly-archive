using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace UgreenWeekly
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--weekly") return Schedule.Run(args[1]);
            bool install = args.Length == 1 && args[0] == "--install";
            if (args.Length != 0 && !install) return 2;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (install && !Installer.Prompt()) return 1;
            Application.Run(new SetupWindow());
            return 0;
        }
    }

    internal sealed class SetupWindow : Form
    {
        private static readonly Color Ink = Color.FromArgb(24, 45, 63);
        private static readonly Color Muted = Color.FromArgb(78, 99, 116);
        private static readonly Color Blue = Color.FromArgb(13, 92, 178);
        private static readonly Color Tint = Color.FromArgb(234, 242, 253);
        private static readonly Color Canvas = Color.FromArgb(243, 246, 250);
        private static readonly Color Green = Color.FromArgb(12, 115, 85);
        private static readonly Color Red = Color.FromArgb(165, 57, 43);
        private readonly TextBox source = new TextBox(), destination = new TextBox();
        private readonly ComboBox weekday = new ComboBox();
        private readonly DateTimePicker time = new DateTimePicker();
        private readonly CheckBox include = new CheckBox();
        private readonly Label badge, note;
        private readonly Button enable, pause, remove;
        private readonly Panel fields;
        private Current current;
        private bool busy;

        private static Font Face(float size, bool bold)
        {
            return new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private static Label Caption(Control parent, string text, int x, int y, int w, int h, Color color, float size, bool bold)
        {
            var label = new Label { Text = text, Font = Face(size, bold), ForeColor = color, BackColor = Color.Transparent,
                AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
            label.SetBounds(x, y, w, h);
            parent.Controls.Add(label);
            return label;
        }

        private static Button ActionButton(Control parent, string text, int x, int y, int w, int h,
            Color background, Color color, EventHandler action)
        {
            var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = background,
                ForeColor = color, Font = Face(14, true), Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = 0;
            button.SetBounds(x, y, w, h);
            button.Click += action;
            parent.Controls.Add(button);
            return button;
        }

        private void PathRow(TextBox box, string title, string hint, int y, bool isNas)
        {
            Caption(fields, title, 24, y, 340, 24, Ink, 15, true);
            var frame = new Panel { BackColor = Color.FromArgb(194, 206, 218) };
            frame.SetBounds(24, y + 33, 510, 38);
            var inside = new Panel { BackColor = Color.White };
            inside.SetBounds(1, 1, 508, 36);
            box.BorderStyle = BorderStyle.None;
            box.SetBounds(10, 8, 488, 24);
            box.AccessibleName = title;
            box.Font = Face(15, false);
            inside.Controls.Add(box);
            frame.Controls.Add(inside);
            fields.Controls.Add(frame);
            ActionButton(fields, "选择文件夹", 546, y + 33, 110, 38, Tint, Blue, delegate
            {
                using (var picker = new FolderBrowserDialog())
                {
                    picker.Description = isNas ? "选择绿联 NAS 的网络共享目录，可选已映射的网络盘" : "选择存放新增文件的本机文件夹";
                    picker.ShowNewFolderButton = true;
                    if (!string.IsNullOrWhiteSpace(box.Text)) picker.SelectedPath = box.Text;
                    if (picker.ShowDialog(this) == DialogResult.OK) box.Text = picker.SelectedPath;
                }
            });
            Caption(fields, hint, 24, y + 75, 632, 22, Muted, 13, false);
        }

        internal SetupWindow()
        {
            Text = "绿联云每周归档";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(736, 626);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ShowIcon = false;
            Font = Face(14, false);
            BackColor = Canvas;
            var icon = new Panel { BackColor = Blue };
            icon.SetBounds(28, 26, 50, 50);
            icon.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Color.White, 3))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    e.Graphics.DrawLines(pen, new [] { new Point(12,30), new Point(12,37), new Point(38,37), new Point(38,30) });
                    e.Graphics.DrawLine(pen, 25, 28, 25, 12);
                    e.Graphics.DrawLines(pen, new [] { new Point(17,20), new Point(25,12), new Point(33,20) });
                }
            };
            Controls.Add(icon);
            Caption(this, "绿联云每周归档", 92, 19, 402, 35, Ink, 24, true);
            Caption(this, "上传到 NAS  ·  回读核对  ·  只清理已验证的源文件", 93, 54, 460, 24, Muted, 14, false);
            badge = Caption(this, "读取设置中", 584, 34, 124, 32, Muted, 13, true);
            badge.TextAlign = ContentAlignment.MiddleCenter;
            badge.BackColor = Color.White;

            fields = new Panel { BackColor = Color.White };
            fields.SetBounds(28, 98, 680, 370);
            Controls.Add(fields);
            PathRow(source, "本机源文件夹", "会检查子文件夹。默认保护首次启用时已有的文件。", 17, false);
            source.TextChanged += delegate { include.Checked = false; };
            PathRow(destination, "绿联云目标路径", @"可粘贴 \\NAS\共享\归档 或选择网络盘。请先在资源管理器中登录。", 127, true);
            Caption(fields, "每周执行时间", 24, 242, 180, 24, Ink, 15, true);
            weekday.DropDownStyle = ComboBoxStyle.DropDownList;
            weekday.Font = Face(16, false);
            weekday.AccessibleName = "每周执行日";
            weekday.Items.AddRange(new object[] { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" });
            weekday.SetBounds(24, 275, 112, 32);
            weekday.SelectedIndex = 0;
            fields.Controls.Add(weekday);
            time.Format = DateTimePickerFormat.Custom;
            time.CustomFormat = "HH:mm";
            time.ShowUpDown = true;
            time.Font = Face(16, false);
            time.AccessibleName = "执行时间";
            time.SetBounds(147, 275, 94, 32);
            time.Value = DateTime.Today.AddHours(22);
            fields.Controls.Add(time);
            Caption(fields, "按本机时间执行，上传完成后开始校验和清理。", 255, 274, 407, 30, Muted, 13, false);
            include.Text = "也归档并清理启用前已有的文件";
            include.ForeColor = Ink;
            include.SetBounds(24, 319, 604, 30);
            fields.Controls.Add(include);
            note = Caption(this, "", 30, 476, 675, 47, Muted, 13, false);
            ActionButton(this, "查看日志", 28, 542, 92, 40, Color.White, Muted, delegate
            {
                if (!Directory.Exists(Store.Logs)) { Info("还没有归档日志。"); return; }
                try { Process.Start(new ProcessStartInfo(Store.Logs) { UseShellExecute = true }); }
                catch (Exception ex) { Failure(ex); }
            });
            pause = ActionButton(this, "暂停", 130, 542, 68, 40, Color.White, Muted, delegate { Stop(false); });
            remove = ActionButton(this, "移除计划", 208, 542, 96, 40, Color.White, Red, delegate { Stop(true); });
            ActionButton(this, "只看预览", 435, 542, 108, 40, Color.White, Blue, delegate { Preview(false); });
            enable = ActionButton(this, "预览并启用", 555, 542, 153, 40, Blue, Color.White, delegate { Preview(true); });
            Caption(this, "运行时需要登录 Windows 并能访问目标共享。关闭本窗口不会停止已启用的计划。", 30, 591, 677, 24, Muted, 12, false);
            FormClosing += delegate(object sender, FormClosingEventArgs args) { if (busy) args.Cancel = true; };
            Shown += delegate { LoadCurrent(); };
        }

        private void Info(string text)
        {
            MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void Failure(Exception ex)
        {
            MessageBox.Show(this, ex.GetBaseException().Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private bool Confirm(string message)
        {
            return MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void Working(bool active, string text)
        {
            busy = active;
            UseWaitCursor = active;
            foreach (Control c in Controls)
                if (c is Button || c == fields) c.Enabled = !active;
            pause.Enabled = !active && current != null && current.Enabled;
            remove.Enabled = !active && current != null;
            note.Text = text;
        }

        private void Display(Current loaded)
        {
            current = loaded;
            if (current != null)
            {
                Plan p = current.Plan;
                source.Text = p.Source;
                destination.Text = p.Destination;
                weekday.SelectedIndex = p.Weekday;
                time.Value = DateTime.Today.AddMinutes(p.Minute);
            }
            include.Checked = current != null && current.Plan.IncludeExisting;
            bool active = current != null && current.Enabled;
            badge.Text = current == null ? "尚未启用" : active ? "已启用" : "已暂停";
            badge.ForeColor = active ? Green : Muted;
            badge.BackColor = active ? Color.FromArgb(220, 244, 235) : Color.White;
            enable.Text = active ? "预览并保存" : "预览并启用";
            Working(false, active ? "当前计划  " + current.Plan.When + "，预计下次 " +
                Schedule.Next(current.Plan, DateTime.Now).ToString("yyyy-MM-dd HH:mm") + "。修改后需重新保存。" :
                "只看预览不会上传或删除。启用后，校验一致的源文件将直接删除，不经过回收站。");
        }

        private void LoadCurrent()
        {
            try { Display(Schedule.Read()); }
            catch (Exception ex)
            {
                badge.Text = "需检查";
                Working(false, "无法核对现有计划。请在 Windows 任务计划程序中检查 " + Schedule.Name);
                enable.Enabled = false;
                Failure(ex);
            }
        }

        internal static string Describe(Plan plan, Batch b, bool saving)
        {
            var sb = new StringBuilder();
            sb.AppendLine("从  " + plan.Source);
            sb.AppendLine("到  " + plan.Destination);
            sb.AppendLine("时间  " + plan.When + "，本机时间");
            sb.AppendLine();
            sb.AppendFormat("当前可归档 {0} 个，约 {1:N1} MB。\n", b.Files.Count, b.Bytes / 1048576.0);
            sb.AppendFormat("保护已有文件 {0} 个，暂缓或跳过 {1} 项。\n", b.Protected, b.Skipped);
            for (int i = 0; i < Math.Min(5, b.Files.Count); i++) sb.AppendLine("  •  " + b.Files[i].Relative);
            if (b.Files.Count > 5) sb.AppendLine("  …");
            sb.AppendLine();
            if (saving)
            {
                sb.AppendLine("启用会在目标目录写入识别标记，并在本机登记每周计划。");
                sb.AppendLine("到点后，上传并校验通过的源文件将永久删除，不进回收站。");
                sb.AppendLine("未通过的文件留在原处，云端已有文件不会被覆盖。");
                sb.AppendLine();
                sb.Append("确认按以上范围启用？");
            }
            else sb.Append("这是只读预览。尚未更改计划、上传或清理文件。");
            return sb.ToString();
        }

        private async void Preview(bool saving)
        {
            if (busy) return;
            string local = source.Text, nas = destination.Text;
            int day = weekday.SelectedIndex, minute = time.Value.Hour * 60 + time.Value.Minute;
            bool all = include.Checked;
            Plan previous = current == null ? null : current.Plan;
            Working(true, "正在核对目录和网络共享，请稍候…");
            try
            {
                Batch preview = null;
                Plan draft = await Task.Run(() => Archive.Draft(local, nas, day, minute, all, previous, out preview));
                UseWaitCursor = false;
                string summary = Describe(draft, preview, saving);
                if (!saving) { Info(summary); return; }
                if (all) summary = "已选择包括启用前的文件，原有保护将取消。\n\n" + summary;
                if (!Confirm(summary)) return;
                Working(true, "正在保存并回读每周计划…");
                Current saved = await Task.Run(() => Schedule.Enable(draft, current));
                Display(saved);
                Info("计划已启用。下次执行时间为 " + Schedule.Next(saved.Plan, DateTime.Now).ToString("yyyy-MM-dd HH:mm") +
                     "。\n本次仅登记计划，没有清理文件。");
            }
            catch (Exception ex) { Failure(ex); LoadCurrentAfterError(); }
            finally { if (busy) Working(false, "请核对两端路径和时间。只有确认启用后才会登记或更新计划。"); }
        }

        private void LoadCurrentAfterError()
        {
            try
            {
                var latest = Schedule.Read();
                if ((latest == null ? "" : latest.Signature) != (current == null ? "" : current.Signature)) Display(latest);
            }
            catch { LoadCurrent(); }
        }

        private void Stop(bool delete)
        {
            if (current == null || busy) return;
            if (!Confirm(delete ? "移除每周计划？已归档文件和日志不会删除。再次启用将重新记录已有文件。" :
                    "暂停每周计划？会保留设置和已归档文件。")) return;
            try { Display(Schedule.Stop(current, delete)); }
            catch (Exception ex) { Failure(ex); LoadCurrentAfterError(); }
        }
    }
}
