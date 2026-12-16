// Hộp thoại cấu hình cảnh báo: bật/tắt từng loại, ngưỡng %, thời gian vi phạm tối thiểu, âm thanh.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace TreSSH.Monitor
{
    public class AlertSettingsForm : Form
    {
        static readonly int[] DurationValues = { 0, 30, 60, 120, 300, 600 };
        static readonly string[] DurationNames = { "Ngay lập tức", "30 giây", "1 phút", "2 phút", "5 phút", "10 phút" };

        readonly CheckBox _enabled = new CheckBox { Text = "Bật cảnh báo", AutoSize = true };
        readonly CheckBox _cpuOn = new CheckBox { Text = "CPU từ", AutoSize = true };
        readonly CheckBox _ramOn = new CheckBox { Text = "RAM từ", AutoSize = true };
        readonly CheckBox _diskOn = new CheckBox { Text = "Đĩa gốc từ", AutoSize = true };
        readonly CheckBox _offOn = new CheckBox { Text = "Mất kết nối tới server", AutoSize = true };
        readonly NumericUpDown _cpu = Pct(), _ram = Pct(), _disk = Pct();
        readonly ComboBox _dur = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        readonly CheckBox _sound = new CheckBox { Text = "Phát âm thanh khi có cảnh báo", AutoSize = true };

        public AlertSettings Result { get; private set; }

        static NumericUpDown Pct() { return new NumericUpDown { Minimum = 1, Maximum = 100, Width = 56 }; }

        public AlertSettingsForm(AlertSettings s)
        {
            Load += (s_, e_) => ThemeManager.Attach(this);   // màu Sáng/Tối theo cài đặt
            Text = "Cảnh báo vượt ngưỡng";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(420, 318);

            int y = 14;
            _enabled.Location = new Point(14, y); Controls.Add(_enabled); y += 32;

            Row(_cpuOn, _cpu, "%  (CPU)", ref y);
            Row(_ramOn, _ram, "%  (RAM đã dùng)", ref y);
            Row(_diskOn, _disk, "%  (phân vùng gốc /)", ref y);
            _offOn.Location = new Point(34, y); Controls.Add(_offOn); y += 34;

            Controls.Add(new Label { Text = "Chỉ báo khi vi phạm kéo dài:", Left = 34, Top = y + 4, Width = 175 });
            foreach (var n in DurationNames) _dur.Items.Add(n);
            _dur.Left = 212; _dur.Top = y; Controls.Add(_dur); y += 32;
            Controls.Add(new Label { Text = "Cú tăng vọt ngắn không làm phiền. Mỗi sự cố báo một lần, và báo lại khi đã ổn.",
                                     Left = 34, Top = y, Width = 372, Height = 34, ForeColor = SystemColors.GrayText });
            y += 40;

            _sound.Location = new Point(34, y); Controls.Add(_sound); y += 38;

            var ok = new Button { Text = "Lưu", DialogResult = DialogResult.OK, Left = 244, Top = y, Width = 80 };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Left = 332, Top = y, Width = 80 };
            ok.Click += (a, b) => Save();
            Controls.AddRange(new Control[] { ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            ClientSize = new Size(420, y + 44);

            _enabled.CheckedChanged += (a, b) => SyncEnabled();
            ApplySettings(s);
        }

        void Row(CheckBox box, NumericUpDown num, string suffix, ref int y)
        {
            box.Location = new Point(34, y + 2); Controls.Add(box);
            num.Location = new Point(150, y); Controls.Add(num);
            Controls.Add(new Label { Text = suffix, Left = 212, Top = y + 4, Width = 190 });
            y += 30;
        }

        void SyncEnabled()
        {
            bool on = _enabled.Checked;
            foreach (Control c in Controls) if (c != _enabled && !(c is Button)) c.Enabled = on;
        }

        void ApplySettings(AlertSettings s)
        {
            _enabled.Checked = s.Enabled;
            _cpuOn.Checked = s.CpuOn; _ramOn.Checked = s.RamOn; _diskOn.Checked = s.DiskOn; _offOn.Checked = s.OfflineOn;
            _cpu.Value = s.CpuPct; _ram.Value = s.RamPct; _disk.Value = s.DiskPct;
            _sound.Checked = s.Sound;
            // Chọn mức gần nhất nếu file cấu hình có giá trị lạ
            int best = 0;
            for (int i = 0; i < DurationValues.Length; i++)
                if (Math.Abs(DurationValues[i] - s.DurationSec) < Math.Abs(DurationValues[best] - s.DurationSec)) best = i;
            _dur.SelectedIndex = best;
            SyncEnabled();
        }

        void Save() { Result = Snapshot(); }

        /// Giá trị hiện đang nhập trong form (selftest CI dùng để kiểm tra form đọc/ghi đúng).
        internal AlertSettings Snapshot()
        {
            return new AlertSettings
            {
                Enabled = _enabled.Checked,
                CpuOn = _cpuOn.Checked, RamOn = _ramOn.Checked, DiskOn = _diskOn.Checked, OfflineOn = _offOn.Checked,
                CpuPct = (int)_cpu.Value, RamPct = (int)_ram.Value, DiskPct = (int)_disk.Value,
                DurationSec = DurationValues[_dur.SelectedIndex],
                Sound = _sound.Checked
            }.Normalized();
        }
    }
}
