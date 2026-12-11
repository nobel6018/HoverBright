using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace HoverBright
{
    /// <summary>
    /// GitHub 릴리스(최신)를 확인해 새 버전이면 exe를 내려받아 교체하고 다시 실행한다.
    /// 실행 중인 exe는 이름을 바꿀 수 있으므로: 현재 exe → .old, 새 exe → 원래 이름, 새로 실행.
    /// </summary>
    static class Updater
    {
        public const string Repo = "nobel6018/HoverBright";
        const string AssetName = "HoverBright.exe";

        public class Release
        {
            public Version Version;
            public string Tag, Url, Sha256, PageUrl;
        }

        public static Version Current
        {
            get { return Assembly.GetExecutingAssembly().GetName().Version; }
        }

        public static string CurrentText
        {
            get { var v = Current; return v.Major + "." + v.Minor + "." + v.Build; }
        }

        static WebClient Client()
        {
            // csc로 빌드한 exe는 대상 프레임워크 정보가 없어 예전 TLS 기본값을 쓸 수 있으므로 명시
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var c = new WebClient();
            c.Headers[HttpRequestHeader.UserAgent] = "HoverBright-Updater";
            return c;
        }

        /// <summary>최신 릴리스 정보. 실패하면 예외.</summary>
        public static Release Latest()
        {
            string json;
            using (var c = Client())
            {
                c.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                c.Encoding = System.Text.Encoding.UTF8;
                json = c.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
            }
            var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            var r = new Release();
            r.Tag = (string)root["tag_name"];
            r.PageUrl = root.ContainsKey("html_url") ? (string)root["html_url"] : null;
            Version v;
            if (!Version.TryParse(r.Tag.TrimStart('v', 'V'), out v)) throw new Exception("알 수 없는 태그: " + r.Tag);
            r.Version = Normalize(v);
            foreach (var o in (IEnumerable)root["assets"])
            {
                var a = (Dictionary<string, object>)o;
                if (!string.Equals((string)a["name"], AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                r.Url = (string)a["browser_download_url"];
                object digest;
                if (a.TryGetValue("digest", out digest) && digest is string && ((string)digest).StartsWith("sha256:"))
                    r.Sha256 = ((string)digest).Substring(7).ToLowerInvariant();
            }
            return r;
        }

        static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }

        public static bool IsNewer(Release r)
        {
            return r != null && r.Url != null && r.Version > Normalize(Current);
        }

        /// <summary>새 exe를 exe 옆에 .new로 내려받고 검증한다. 경로를 돌려준다.</summary>
        public static string Download(Release r)
        {
            string target = Application.ExecutablePath + ".new";
            if (File.Exists(target)) File.Delete(target);
            using (var c = Client()) c.DownloadFile(r.Url, target);

            byte[] data = File.ReadAllBytes(target);
            if (data.Length < 4096 || data[0] != 'M' || data[1] != 'Z')
            {
                File.Delete(target);
                throw new Exception("내려받은 파일이 실행 파일이 아닙니다.");
            }
            if (r.Sha256 != null)
            {
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                if (hash != r.Sha256)
                {
                    File.Delete(target);
                    throw new Exception("내려받은 파일의 해시가 맞지 않습니다.");
                }
            }
            return target;
        }

        /// <summary>exe를 교체하고 새 버전을 실행한다. 호출한 쪽은 곧바로 종료해야 한다.</summary>
        public static void ApplyAndRestart(string newPath)
        {
            string exe = Application.ExecutablePath;
            string old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Move(newPath, exe); }
            catch { File.Move(old, exe); throw; }
            Process.Start(new ProcessStartInfo(exe, "--after-update") { UseShellExecute = false });
        }

        /// <summary>업데이트 후 남은 .old/.new 정리 (이전 프로세스가 끝날 때까지 잠시 실패할 수 있음).</summary>
        public static void Cleanup()
        {
            foreach (var ext in new[] { ".old", ".new" })
            {
                string p = Application.ExecutablePath + ext;
                for (int i = 0; i < 20 && File.Exists(p); i++)
                {
                    try { File.Delete(p); }
                    catch { System.Threading.Thread.Sleep(500); }
                }
            }
        }
    }
}
