// Lõi kiểm tra bản mới qua GitHub Releases. THUẦN logic (không đụng WinForms) → test được bằng winapp.tests.
// App KHÔNG tự tải/tự chạy gì: chỉ báo có bản mới và mở link tải trên github.com cho người dùng tự thay tệp.
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TreSSH
{
    /// Phiên bản dạng "26.7.3" (hoặc tag "v26.7.3"). Thành phần thiếu coi là 0; có chữ (vd "-beta") → không hợp lệ.
    public sealed class AppVersion : IComparable<AppVersion>
    {
        readonly int[] _p;
        readonly string _text;
        AppVersion(int[] parts, string text) { _p = parts; _text = text; }

        public static bool TryParse(string s, out AppVersion v)
        {
            v = null;
            if (s == null) return false;
            var t = s.Trim();
            if (t.StartsWith("v") || t.StartsWith("V")) t = t.Substring(1);
            var comps = t.Split('.');
            if (comps.Length > 4) return false;
            var p = new int[4];
            for (int i = 0; i < comps.Length; i++)
            {
                var c = comps[i];
                if (c.Length == 0 || c.Length > 6 || !c.All(ch => ch >= '0' && ch <= '9')) return false;
                p[i] = int.Parse(c, System.Globalization.CultureInfo.InvariantCulture);
            }
            v = new AppVersion(p, t);
            return true;
        }

        public int CompareTo(AppVersion o)
        {
            for (int i = 0; i < 4; i++) { int c = _p[i].CompareTo(o._p[i]); if (c != 0) return c; }
            return 0;
        }

        public override string ToString() { return _text; }
    }

    public sealed class ReleaseAsset { public string Name; public string Url; }

    public sealed class Release
    {
        public string Tag, Body, Page;
        public bool Draft, Prerelease;
        public List<ReleaseAsset> Assets = new List<ReleaseAsset>();
    }

    public sealed class UpdateInfo { public string Version, Notes, PageUrl, DownloadUrl, AssetName; }

    public enum UpdateState { Available, UpToDate, NoRelease }

    public sealed class UpdateResult { public UpdateState State; public UpdateInfo Info; public string Latest; }

    public static class UpdateCore
    {
        public const string Repo = "habvtng/ssh";
        public const string ApiUrl = "https://api.github.com/repos/habvtng/ssh/releases?per_page=30";

        /// Chỉ mở link HTTPS thuộc đúng repo của app trên github.com (dữ liệu release là từ mạng, không tin mù).
        public static bool IsTrusted(string url)
        {
            Uri u;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            return u.Scheme == Uri.UriSchemeHttps && string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                && u.UserInfo.Length == 0 && u.IsDefaultPort && u.AbsolutePath.StartsWith("/" + Repo + "/", StringComparison.Ordinal);
        }

        public static bool IsWindowsAsset(string name) { return string.Equals(name, "TreSSH.exe", StringComparison.OrdinalIgnoreCase); }

        public static List<Release> Parse(string json)
        {
            var list = new List<Release>();
            foreach (var o in JArray.Parse(json).OfType<JObject>())
            {
                var r = new Release
                {
                    Tag = (string)o["tag_name"], Body = (string)o["body"], Page = (string)o["html_url"],
                    Draft = (bool?)o["draft"] ?? false, Prerelease = (bool?)o["prerelease"] ?? false,
                };
                var assets = o["assets"] as JArray;
                if (assets != null)
                    foreach (var a in assets.OfType<JObject>())
                        r.Assets.Add(new ReleaseAsset { Name = (string)a["name"], Url = (string)a["browser_download_url"] });
                list.Add(r);
            }
            return list;
        }

        /// Bản phát hành mới nhất (bỏ nháp / thử nghiệm) CÓ tệp cho Windows, so với phiên bản đang chạy.
        public static UpdateResult Evaluate(IEnumerable<Release> releases, string current)
        {
            Release best = null; ReleaseAsset bestAsset = null; AppVersion bestV = null;
            foreach (var r in releases)
            {
                if (r.Draft || r.Prerelease) continue;
                AppVersion v;
                var a = r.Assets.FirstOrDefault(x => IsWindowsAsset(x.Name));
                if (a == null || !AppVersion.TryParse(r.Tag, out v)) continue;
                if (bestV == null || bestV.CompareTo(v) < 0) { best = r; bestAsset = a; bestV = v; }
            }
            if (best == null) return new UpdateResult { State = UpdateState.NoRelease };
            AppVersion cur;
            if (!AppVersion.TryParse(current, out cur)) AppVersion.TryParse("0", out cur);   // không đọc được → vẫn báo
            if (cur.CompareTo(bestV) >= 0) return new UpdateResult { State = UpdateState.UpToDate, Latest = bestV.ToString() };
            if (!IsTrusted(best.Page) || !IsTrusted(bestAsset.Url)) return new UpdateResult { State = UpdateState.NoRelease };
            var notes = best.Body ?? "";
            if (notes.Length > 2000) notes = notes.Substring(0, 2000);
            return new UpdateResult
            {
                State = UpdateState.Available, Latest = bestV.ToString(),
                Info = new UpdateInfo { Version = bestV.ToString(), Notes = notes, PageUrl = best.Page, DownloadUrl = bestAsset.Url, AssetName = bestAsset.Name }
            };
        }

        /// Tự kiểm tra tối đa mỗi ngày một lần (đồng hồ bị chỉnh lùi thì kiểm tra lại).
        public static bool ShouldAutoCheck(bool enabled, DateTime lastUtc, DateTime nowUtc)
        {
            if (!enabled) return false;
            var d = nowUtc - lastUtc;
            return d.TotalHours >= 24 || d.TotalSeconds < 0;
        }
    }
}
