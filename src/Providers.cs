using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Calio
{
    /// <summary>A connected online account. Stored encrypted.</summary>
    public class Account
    {
        /// <summary>google, microsoft or caldav. Empty in data saved before 2.1, which only had Google.</summary>
        public string Provider { get; set; }
        public string Email { get; set; }
        public string RefreshToken { get; set; }
        public string Server { get; set; }
        public string Home { get; set; }
        public string Password { get; set; }
        public bool NeedsSignIn { get; set; }
        internal string AccessToken;
        internal DateTime Expires;

        internal string Source { get { return Provider ?? "google"; } }
        /// <summary>Tells accounts apart when the same address is used with several services.</summary>
        internal string Key { get { return Source == "google" ? Email : Source + ":" + (Server == null ? "" : Server + ":") + Email; } }
    }

    class FriendlyException : Exception
    {
        public readonly int Status;
        public FriendlyException(string message, int status = 0) : base(message) { Status = status; }
    }

    /// <summary>What Calio needs from an online calendar service.</summary>
    abstract class Provider
    {
        public abstract string NameOf(Account account);
        public abstract Task<List<CalendarInfo>> GetCalendarsAsync(Account account);
        public abstract Task<List<CalEvent>> GetEventsAsync(Account account, CalendarInfo calendar, DateTime from, DateTime to);
        public abstract Task<CalEvent> SaveAsync(Account account, CalendarInfo calendar, CalEvent ev, CalEvent original, CalendarInfo originalCalendar);
        public abstract Task DeleteAsync(Account account, CalendarInfo calendar, CalEvent ev);
        public virtual Task RevokeAsync(Account account) { return Task.FromResult(true); }

        protected static HttpClient NewHttp()
        {
            var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) {
                Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64000000
            };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Calio/2.2.1");
            return http;
        }
    }

    static class Edge
    {
        public static void Open(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https") return;
            string path = null;
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                using (var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"))
                    if (path == null && key != null) path = key.GetValue(null) as string;
            if (path != null && File.Exists(path)) Process.Start(new ProcessStartInfo(path, "\"" + uri.AbsoluteUri.Replace("\\", "%5C") + "\"") { UseShellExecute = false });
            else Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
    }

    /// <summary>OAuth 2.0 for installed apps: the system browser, PKCE, a state check and a loopback redirect.</summary>
    abstract class OAuthProvider : Provider
    {
        internal static Action<string> OpenBrowser = Edge.Open;
        readonly HttpClient http = NewHttp();
        public string ClientId, ClientSecret;
        /// <summary>Raised when the service replaces the long-term token, so the new one can be stored.</summary>
        public event Action TokenChanged = delegate { };

        public abstract bool Configured { get; }
        protected abstract string Service { get; }
        protected abstract string SourceName { get; }
        protected abstract string AuthAddress { get; }
        protected abstract string TokenAddress { get; }
        protected abstract string Scopes { get; }
        protected abstract string RedirectHost { get; }
        protected abstract Dictionary<string, string> AuthExtras { get; }
        protected abstract Exception Failure(int status, Dictionary<string, object> reply);
        protected virtual void CheckGranted(Dictionary<string, object> token) { }

        public override string NameOf(Account account) { return Service; }

        static string Random64(int bytes)
        {
            var data = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return Base64Url(data);
        }

        static string Base64Url(byte[] data) { return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        protected static string Query(Dictionary<string, string> values)
        {
            return string.Join("&", values.Where(p => p.Value != null).Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        }

        public async Task<Account> SignInAsync(CancellationToken cancel)
        {
            var verifier = Random64(48);
            var state = Random64(24);
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var redirect = "http://" + RedirectHost + ":" + ((IPEndPoint)listener.LocalEndpoint).Port;
                var query = new Dictionary<string, string> {
                    {"client_id", ClientId}, {"redirect_uri", redirect}, {"response_type", "code"}, {"scope", Scopes},
                    {"code_challenge", challenge}, {"code_challenge_method", "S256"}, {"state", state}
                };
                foreach (var extra in AuthExtras) query[extra.Key] = extra.Value;
                OpenBrowser(AuthAddress + "?" + Query(query));
                string code;
                using (cancel.Register(listener.Stop))
                {
                    try { code = await WaitForCode(listener, state); }
                    catch (Exception)
                    {
                        if (cancel.IsCancellationRequested) throw new FriendlyException("Sign-in was cancelled or timed out.");
                        throw;
                    }
                }
                var token = await TokenRequest(new Dictionary<string, string> {
                    {"client_id", ClientId}, {"client_secret", ClientSecret}, {"code", code}, {"code_verifier", verifier},
                    {"grant_type", "authorization_code"}, {"redirect_uri", redirect}
                });
                CheckGranted(token);
                if (token.Str("refresh_token") == null) throw new FriendlyException(Service + " didn't return a long-term sign-in. Please try again.");
                var account = new Account { Provider = SourceName };
                Remember(account, token);
                var calendars = await GetCalendarsAsync(account);
                var primary = calendars.FirstOrDefault(c => c.Primary) ?? calendars.FirstOrDefault();
                account.Email = AddressOf(primary) ?? Service + " account";
                return account;
            }
            finally { listener.Stop(); }
        }

        protected abstract string AddressOf(CalendarInfo primary);

        async Task<string> WaitForCode(TcpListener listener, string state)
        {
            while (true)
                using (var client = await listener.AcceptTcpClientAsync())
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var buffer = new byte[16384];
                    var read = stream.ReadAsync(buffer, 0, buffer.Length);
                    // Browsers open speculative connections that never send anything.
                    if (await Task.WhenAny(read, Task.Delay(3000)) != read || read.IsFaulted) continue;
                    var line = Encoding.ASCII.GetString(buffer, 0, read.Result).Split('\r')[0].Split(' ');
                    if (line.Length < 2) continue;
                    int mark = line[1].IndexOf('?');
                    var query = (mark < 0 ? "" : line[1].Substring(mark + 1)).Split('&').Select(p => p.Split('='))
                        .Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));
                    bool ours = query.ContainsKey("state") && query["state"] == state;
                    bool ok = ours && query.ContainsKey("code");
                    var body = "<!doctype html><meta charset=utf-8><title>Calio</title><body style=\"font:16px 'Segoe UI Variable','Segoe UI';display:grid;place-items:center;height:90vh;background:#202020;color:#fff\"><div><h2>"
                        + (ok ? "Calio is connected" : "Sign-in didn't finish") + "</h2><p>You can close this tab.</p></div>";
                    var bytes = Encoding.UTF8.GetBytes("HTTP/1.1 " + (ours ? "200 OK" : "404 Not Found")
                        + "\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
                    await stream.WriteAsync(bytes, 0, bytes.Length);
                    if (ok) return query["code"];
                    if (ours) throw new FriendlyException(Declined);
                }
        }

        protected virtual string Declined { get { return Service + " sign-in was declined."; } }

        async Task<Dictionary<string, object>> TokenRequest(Dictionary<string, string> form)
        {
            using (var response = await http.PostAsync(TokenAddress, new FormUrlEncodedContent(form.Where(p => !string.IsNullOrEmpty(p.Value)))))
            {
                var json = SafeRead(await response.Content.ReadAsStringAsync());
                if (response.IsSuccessStatusCode) return json;
                var error = json.Str("error");
                if (error == "invalid_grant" || error == "interaction_required" || error == "consent_required")
                    throw new FriendlyException(Service + " sign-in expired. Sign in again in Settings.", 401);
                if (error == "invalid_client" || error == "unauthorized_client")
                    throw new FriendlyException(Service + " rejected the key. Check it in Settings.");
                throw new FriendlyException(Service + " sign-in failed (" + (error ?? ((int)response.StatusCode).ToString()) + ").", (int)response.StatusCode);
            }
        }

        static Dictionary<string, object> SafeRead(string text)
        {
            try { return Json.Read(text); }
            catch (ArgumentException) { return new Dictionary<string, object>(); }
            catch (InvalidOperationException) { return new Dictionary<string, object>(); }
        }

        void Remember(Account account, Dictionary<string, object> token)
        {
            account.AccessToken = token.Str("access_token");
            account.Expires = DateTime.UtcNow.AddSeconds(Convert.ToInt32(token.Get("expires_in") ?? 3600) - 60);
            account.NeedsSignIn = false;
            var refresh = token.Str("refresh_token");
            if (refresh == null || refresh == account.RefreshToken) return;
            bool replaced = account.RefreshToken != null;
            account.RefreshToken = refresh;
            if (replaced) TokenChanged();
        }

        protected async Task Post(string url, Dictionary<string, string> form) { using (await http.PostAsync(url, new FormUrlEncodedContent(form))) { } }

        protected async Task<Dictionary<string, object>> Call(Account account, HttpMethod method, string url, object body = null, string etag = null, string prefer = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (account.AccessToken == null || DateTime.UtcNow >= account.Expires)
                {
                    try
                    {
                        Remember(account, await TokenRequest(new Dictionary<string, string> {
                            {"client_id", ClientId}, {"client_secret", ClientSecret}, {"refresh_token", account.RefreshToken}, {"grant_type", "refresh_token"}
                        }));
                    }
                    catch (FriendlyException e)
                    {
                        if (e.Status == 401) account.NeedsSignIn = true;
                        throw;
                    }
                }
                using (var request = new HttpRequestMessage(method, url))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
                    if (etag != null) request.Headers.TryAddWithoutValidation("If-Match", etag);
                    if (prefer != null) request.Headers.TryAddWithoutValidation("Prefer", prefer);
                    if (body != null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
                    using (var response = await http.SendAsync(request))
                    {
                        var text = await response.Content.ReadAsStringAsync();
                        if (response.IsSuccessStatusCode) return text == "" ? null : await Task.Run(() => SafeRead(text));
                        int status = (int)response.StatusCode;
                        if (status == 401 && attempt == 0) { account.AccessToken = null; continue; }
                        if (status == 412) throw new FriendlyException("This event changed in " + Service + ". It has been refreshed; please try again.", status);
                        if (status == 404 || status == 410) throw new FriendlyException("This event no longer exists in " + Service + ".", status);
                        if (status == 429) throw new FriendlyException(Service + " is busy. Calio will try again at the next sync.", status);
                        throw Failure(status, SafeRead(text));
                    }
                }
            }
        }
    }
}
