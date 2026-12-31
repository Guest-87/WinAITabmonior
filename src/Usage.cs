using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace AiUsageTaskbar
{
    /// <summary>One rate-limit window, as percent used.</summary>
    public sealed class Window
    {
        public double Percent { get; set; }
        public DateTime? ResetsAtUtc { get; set; }
    }

    public sealed class Usage
    {
        public Window FiveHour { get; set; }
        public Window Week { get; set; }
        public DateTime FetchedAtUtc { get; set; }
    }

    /// <summary>A failure with a message meant for the user.</summary>
    public sealed class UsageException : Exception
    {
        /// <summary>Wait at least this long before asking again.</summary>
        public TimeSpan? RetryAfter { get; private set; }
        public UsageException(string message, TimeSpan? retryAfter = null) : base(message) { RetryAfter = retryAfter; }
    }

    public interface IUsageSource
    {
        string Name { get; }
        TimeSpan Interval { get; }
        /// <summary>The CLI's sign-in file. A change to it triggers a new fetch.</summary>
        string CredentialPath { get; }
        /// <summary>Blocking; call off the UI thread.</summary>
        Usage Fetch();
    }

    public static class Json
    {
        public static Dictionary<string, object> Parse(string text)
        {
            var o = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>;
            if (o == null) throw new FormatException("JSON object expected");
            return o;
        }
        public static object Get(Dictionary<string, object> o, string key)
        {
            object v;
            return o != null && o.TryGetValue(key, out v) ? v : null;
        }
        public static Dictionary<string, object> Obj(Dictionary<string, object> o, string key) { return Get(o, key) as Dictionary<string, object>; }
        public static string Str(Dictionary<string, object> o, string key) { return Get(o, key) as string; }
        public static double? Num(Dictionary<string, object> o, string key)
        {
            var v = Get(o, key);
            return v is int || v is long || v is decimal || v is double ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : (double?)null;
        }
    }

    internal static class Http
    {
        public static string Get(string url, string token, Action<HttpWebRequest> configure, string service)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = req.ReadWriteTimeout = 20000;
            req.AllowAutoRedirect = false; // never forward the token to another host
            req.Accept = "application/json";
            req.UserAgent = "ai-usage-taskbar/1.0";
            req.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            if (configure != null) configure(req);
            try
            {
                using (var res = (HttpWebResponse)req.GetResponse())
                {
                    if (res.StatusCode != HttpStatusCode.OK)
                        throw new UsageException(service + " 回應 HTTP " + (int)res.StatusCode);
                    using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8)) return r.ReadToEnd();
                }
            }
            catch (WebException e)
            {
                using (var res = e.Response as HttpWebResponse)
                {
                    if (res == null) throw new UsageException("無法連線到 " + service);
                    int code = (int)res.StatusCode;
                    if (code == 401) throw new UsageException("登入已過期，請開啟一次 " + service);
                    if (code == 429)
                    {
                        int s;
                        var wait = int.TryParse(res.Headers["Retry-After"], out s) && s > 0 ? s : 0;
                        throw new UsageException("查詢太頻繁，稍後自動重試", TimeSpan.FromSeconds(Math.Max(600, Math.Min(wait, 7200))));
                    }
                    throw new UsageException(service + " 回應 HTTP " + code);
                }
            }
        }
    }

    public static class Files
    {
        /// <summary>Reads a file that another program may have open.</summary>
        public static string ReadShared(string path)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(f, Encoding.UTF8)) return r.ReadToEnd();
        }
        public static string HomeDir(string env, string name)
        {
            var v = Environment.GetEnvironmentVariable(env);
            return string.IsNullOrWhiteSpace(v) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name) : v;
        }
    }

    public sealed class ClaudeSource : IUsageSource
    {
        readonly string _dir;
        public ClaudeSource(string dir = null) { _dir = dir ?? Files.HomeDir("CLAUDE_CONFIG_DIR", ".claude"); }
        public string Name { get { return "Claude"; } }
        public TimeSpan Interval { get { return TimeSpan.FromMinutes(5); } }
        public string CredentialPath { get { return Path.Combine(_dir, ".credentials.json"); } }

        public Usage Fetch()
        {
            string token;
            try { token = ReadToken(DateTime.UtcNow); }
            catch (UsageException) when (File.Exists(CredentialPath) && ClaudeCli.RenewSignIn()) { token = ReadToken(DateTime.UtcNow); }
            return Parse(Http.Get("https://api.anthropic.com/api/oauth/usage", token,
                r => r.Headers["anthropic-beta"] = "oauth-2025-04-20", "Claude Code"), DateTime.UtcNow);
        }

        public string ReadToken(DateTime nowUtc)
        {
            if (!File.Exists(CredentialPath)) throw new UsageException("尚未登入，請按右鍵選「登入 Claude」");
            Dictionary<string, object> oauth;
            try { oauth = Json.Obj(Json.Parse(Files.ReadShared(CredentialPath)), "claudeAiOauth"); }
            catch (Exception) { throw new UsageException("無法讀取 Claude Code 登入資料"); }
            var token = Json.Str(oauth, "accessToken");
            if (string.IsNullOrEmpty(token)) throw new UsageException("Claude Code 尚未用訂閱帳號登入");
            var exp = Json.Num(oauth, "expiresAt");
            // Refreshing rotates the refresh token and could sign Claude Code out, so that is left to Claude Code (see ClaudeCli).
            if (exp.HasValue && Time.FromUnix(exp.Value / 1000) <= nowUtc) throw new UsageException("登入已過期，請開啟一次 Claude Code");
            return token;
        }

        public static Usage Parse(string json, DateTime nowUtc)
        {
            var o = Json.Parse(json);
            if (!o.ContainsKey("five_hour") && !o.ContainsKey("seven_day")) throw new UsageException("Claude 用量格式已變更");
            return new Usage { FiveHour = Win(o, "five_hour"), Week = Win(o, "seven_day"), FetchedAtUtc = nowUtc };
        }

        static Window Win(Dictionary<string, object> o, string key)
        {
            if (!o.ContainsKey(key)) return null;
            var w = Json.Obj(o, key);
            // A null window means that none has started, so nothing is used.
            DateTimeOffset t;
            return new Window
            {
                Percent = Json.Num(w, "utilization") ?? 0,
                ResetsAtUtc = DateTimeOffset.TryParse(Json.Str(w, "resets_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t) ? t.UtcDateTime : (DateTime?)null
            };
        }
    }

    public sealed class CodexSource : IUsageSource
    {
        readonly string _dir;
        public CodexSource(string dir = null) { _dir = dir ?? Files.HomeDir("CODEX_HOME", ".codex"); }
        public string Name { get { return "Codex"; } }
        public TimeSpan Interval { get { return TimeSpan.FromMinutes(3); } }
        public string CredentialPath { get { return Path.Combine(_dir, "auth.json"); } }

        public Usage Fetch()
        {
            try
            {
                if (!File.Exists(CredentialPath)) throw new UsageException("找不到 Codex 登入資料，請先登入 Codex");
                Dictionary<string, object> tokens;
                try { tokens = Json.Obj(Json.Parse(Files.ReadShared(CredentialPath)), "tokens"); }
                catch (Exception) { throw new UsageException("無法讀取 Codex 登入資料"); }
                var token = Json.Str(tokens, "access_token");
                if (string.IsNullOrEmpty(token)) throw new UsageException("Codex 尚未用 ChatGPT 帳號登入");
                var account = Json.Str(tokens, "account_id");
                return Parse(Http.Get("https://chatgpt.com/backend-api/wham/usage", token,
                    r => { if (!string.IsNullOrEmpty(account)) r.Headers["ChatGPT-Account-Id"] = account; }, "Codex"), DateTime.UtcNow);
            }
            catch (UsageException)
            {
                // Codex also logs its limits after each turn. That can be old, so the caller sees its real time.
                var logged = FromSessionLogs(DateTime.UtcNow);
                if (logged != null) return logged;
                throw;
            }
        }

        public static Usage Parse(string json, DateTime nowUtc)
        {
            var limit = Json.Obj(Json.Parse(json), "rate_limit");
            if (limit == null) throw new UsageException("Codex 沒有回傳用量");
            return Pick(new[] { "primary_window", "secondary_window" }.Select(k => Json.Obj(limit, k)),
                w => Json.Num(w, "limit_window_seconds") / 60, "reset_at", nowUtc);
        }

        /// <summary>Tells the windows apart by length, because a plan may report only one of them.</summary>
        static Usage Pick(IEnumerable<Dictionary<string, object>> windows, Func<Dictionary<string, object>, double?> minutes, string resetKey, DateTime at)
        {
            var u = new Usage { FetchedAtUtc = at };
            foreach (var w in windows.Where(x => x != null))
            {
                var reset = Json.Num(w, resetKey);
                var win = new Window { Percent = Json.Num(w, "used_percent") ?? 0, ResetsAtUtc = reset.HasValue ? Time.FromUnix(reset.Value) : (DateTime?)null };
                var m = minutes(w) ?? 0;
                if (Math.Abs(m - 300) <= 5) u.FiveHour = win;
                else if (Math.Abs(m - 10080) <= 60) u.Week = win;
            }
            return u;
        }

        public Usage FromSessionLogs(DateTime nowUtc)
        {
            try
            {
                var root = Path.Combine(_dir, "sessions");
                // sessions/yyyy/MM/dd, by local date. A long session keeps writing to the folder of its first day.
                var files = Enumerable.Range(0, 8).Select(d => nowUtc.ToLocalTime().AddDays(-d))
                    .Select(d => Path.Combine(root, d.ToString("yyyy", CultureInfo.InvariantCulture), d.ToString("MM", CultureInfo.InvariantCulture), d.ToString("dd", CultureInfo.InvariantCulture)))
                    .Where(Directory.Exists).SelectMany(d => new DirectoryInfo(d).GetFiles("*.jsonl"))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(5);
                Usage best = null;
                foreach (var f in files)
                {
                    var u = LastInLog(Tail(f.FullName, 2 << 20), f.LastWriteTimeUtc);
                    if (u != null && (best == null || u.FetchedAtUtc > best.FetchedAtUtc)) best = u;
                }
                return best;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static string Tail(string path, int bytes)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (f.Length > bytes) f.Seek(-bytes, SeekOrigin.End);
                using (var r = new StreamReader(f, Encoding.UTF8)) return r.ReadToEnd();
            }
        }

        public static Usage LastInLog(string text, DateTime fallbackTimeUtc)
        {
            var lines = text.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (!lines[i].Contains("\"rate_limits\"")) continue;
                Dictionary<string, object> line;
                try { line = Json.Parse(lines[i]); } catch (Exception) { continue; } // cut or half-written line
                var limits = Json.Obj(Json.Obj(line, "payload"), "rate_limits");
                var id = Json.Str(limits, "limit_id");
                if (limits == null || (id != null && id != "codex")) continue; // another model's own limit
                DateTimeOffset t;
                var at = DateTimeOffset.TryParse(Json.Str(line, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t) ? t.UtcDateTime : fallbackTimeUtc;
                var u = Pick(new[] { "primary", "secondary" }.Select(k => Json.Obj(limits, k)), w => Json.Num(w, "window_minutes"), "resets_at", at);
                if (u.FiveHour != null || u.Week != null) return u;
            }
            return null;
        }
    }

    public static class Time
    {
        public static DateTime FromUnix(double seconds) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds); }
    }
}
