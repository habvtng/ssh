// Cài đặt giao diện lưu ở %APPDATA%\TreSSH\settings.json (cùng thư mục hosts.json; test dùng HostStore.DirOverride).
using System;
using System.IO;
using Newtonsoft.Json;

namespace TreSSH
{
    public class AppSettings
    {
        public AppearanceMode Appearance = AppearanceMode.System;
        public string TerminalTheme = global::TreSSH.TerminalTheme.DefaultId;
        // Kiểm tra bản mới
        public bool CheckUpdates = true;
        public DateTime LastUpdateCheckUtc = DateTime.MinValue;
        public string SkippedVersion = "";

        static string Path_ { get { return Path.Combine(HostStore.Dir, "settings.json"); } }

        /// Đọc cài đặt; tệp thiếu/hỏng/giá trị lạ → mặc định (không bao giờ ném lỗi làm app không mở được).
        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (File.Exists(Path_))
                {
                    var loaded = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(Path_));
                    if (loaded != null) s = loaded;
                }
            }
            catch { /* tệp hỏng → mặc định */ }
            if (!Enum.IsDefined(typeof(AppearanceMode), s.Appearance)) s.Appearance = AppearanceMode.System;
            s.TerminalTheme = global::TreSSH.TerminalTheme.Find(s.TerminalTheme).Id;
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(HostStore.Dir);
                var tmp = Path_ + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented));
                if (File.Exists(Path_)) File.Delete(Path_);
                File.Move(tmp, Path_);
            }
            catch { /* không ghi được thì giữ cài đặt trong bộ nhớ */ }
        }
    }
}
