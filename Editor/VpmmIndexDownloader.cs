using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using CacheData = hackebein.vpm.packager.editor.VpmmIndexCache.CacheData;

namespace hackebein.vpm.packager.editor
{
    internal static class VpmmIndexDownloader
    {
        private static Feed _public, _private;
        private static CacheData _current;
        private static event Action<CacheData> Changed;
        private static double _nextCheck;
        internal static bool IsRefreshing => _public?.Busy == true || _private?.Busy == true;

        static VpmmIndexDownloader()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
        }

        internal static void Subscribe(VpmPackagerProjectSettings.Data settings, Action<CacheData> listener)
        {
            Configure(settings, editingKey: false);
            if (Changed == null) EditorApplication.update += CheckWhileOpen;
            Changed += listener;
            listener(_current);
            Refresh();
        }

        internal static void Unsubscribe(Action<CacheData> listener)
        {
            Changed -= listener;
            if (Changed == null) EditorApplication.update -= CheckWhileOpen;
        }

        internal static void SettingsChanged(VpmPackagerProjectSettings.Data settings)
        {
            Configure(settings, editingKey: true);
        }

        private static void Configure(VpmPackagerProjectSettings.Data settings, bool editingKey)
        {
            var url = (settings.vpmmBaseUrl ?? "https://vpmm.dev").Trim().TrimEnd('/');
            var key = (settings.vpmmApiKey ?? "").Trim();
            var newServer = _public?.Url != url;
            if (!newServer && (_private?.Key ?? "") == key) return;

            if (newServer)
            {
                _public?.Cancel();
                _public = new Feed(url, "");
            }
            _private?.Cancel();
            _private = key.Length == 0 ? null : new Feed(url, key);
            Publish(_public.Data); // Immediately discard the old account, including during password edits.
            if (editingKey)
            {
                if (newServer) _public.Refresh();
                _private?.Refresh(debounce: true);
            }
        }

        private static void CheckWhileOpen()
        {
            if (EditorApplication.timeSinceStartup >= _nextCheck) Refresh();
        }

        private static void Refresh()
        {
            _nextCheck = EditorApplication.timeSinceStartup + 300;
            _public.Refresh();
            _private?.Refresh();
        }

        private static void Publish(CacheData next)
        {
            if (next == _current) return;
            _current = next;
            Changed?.Invoke(next);
        }

        private static void Stop()
        {
            EditorApplication.update -= CheckWhileOpen;
            _public?.Cancel();
            _private?.Cancel();
            Changed = null;
        }

        // Each feed owns one in-flight request. Unity callbacks resume on the editor thread.
        private sealed class Feed
        {
            internal readonly string Url, Key;
            internal CacheData Data { get; private set; }
            private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
            internal bool Busy { get; private set; }

            internal Feed(string url, string key) { Url = url; Key = key; }
            internal void Cancel() => _lifetime.Cancel();

            private async Task Apply(CacheData data, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Data = data;
                var shared = _public.Data;
                var account = _private?.Data;
                var combined = shared == null || account == null ? shared ?? account :
                    await Task.Run(() => VpmmIndexCache.Combine(shared, account), token);

                // The other feed or the selected account may have changed during the merge.
                if (!token.IsCancellationRequested && shared == _public.Data && account == _private?.Data)
                    Publish(combined);
            }

            internal async void Refresh(bool debounce = false)
            {
                if (Busy) return;
                Busy = true;
                var token = _lifetime.Token;
                try
                {
                    if (debounce) await Task.Delay(750, token);
                    if (Data == null)
                    {
                        var saved = await Task.Run(() => VpmmIndexCache.Load(Url, Key), token);
                        if (saved != null) await Apply(saved, token);
                    }

                    var previous = Data;
                    var fresh = await Task.Run(() => Download(Url, Key, previous, token), token);
                    if (fresh != previous) await Apply(fresh, token);
                }
                catch (OperationCanceledException) { } // Timeout, changed key or domain reload.
                catch (HttpRequestException) { } // Stay usable offline and retry on the next check.
                catch (FormatException) { } // Ignore invalid responses and partial keys.
                finally { Busy = false; }
            }
        }

        // Construct the HTTP stack on the worker too. Never share credentials between requests.
        private static readonly Lazy<HttpClient> Client = new Lazy<HttpClient>(() =>
            new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = false,
                UseCookies = false
            }) { Timeout = TimeSpan.FromSeconds(30) });

        private static async Task<CacheData> Download(string url, string key, CacheData previous, CancellationToken token)
        {
            var path = "/index.json";
            if (key.Length > 0)
            {
                using (var auth = await Get(url + "/api/auth", key, null, token))
                {
                    var account = ExtractAccountId(await ReadJson(auth));
                    if (string.IsNullOrWhiteSpace(account)) return previous;
                    path = "/index-" + Uri.EscapeDataString(account) + ".json";
                }
            }

            using (var response = await Get(url + path, key, previous?.etag, token))
            {
                if (response.StatusCode == HttpStatusCode.NotModified) return previous;
                var fresh = VpmmIndexCache.Parse(await ReadJson(response), response.Headers.ETag?.ToString(), key.Length > 0);
                if (fresh == null) return previous;

                token.ThrowIfCancellationRequested();
                try { VpmmIndexCache.Save(url, key, fresh, token); }
                catch (IOException) { } // A locked cache must not prevent in-memory updates.
                catch (UnauthorizedAccessException) { }
                return fresh;
            }
        }

        private static async Task<HttpResponseMessage> Get(string url, string key, string etag, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                if (EntityTagHeaderValue.TryParse(etag, out var validator)) request.Headers.IfNoneMatch.Add(validator);
                return await Client.Value.SendAsync(request, token);
            }
        }

        private static async Task<Dictionary<string, object>> ReadJson(HttpResponseMessage response)
        {
            response.EnsureSuccessStatusCode();
            return VpmJsonIO.Deserialize(await response.Content.ReadAsStringAsync()) as Dictionary<string, object>;
        }

        private static string ExtractAccountId(Dictionary<string, object> authRoot)
        {
            // Best-effort: handle a few possible shapes.
            if (authRoot == null) return null;

            if (authRoot.TryGetValue("account_id", out var a) && a != null)
                return a.ToString();

            if (authRoot.TryGetValue("accountId", out var b) && b != null)
                return b.ToString();

            // Sometimes wrapped.
            if (authRoot.TryGetValue("data", out var d) && d is Dictionary<string, object> dd)
            {
                if (dd.TryGetValue("account_id", out var a2) && a2 != null) return a2.ToString();
                if (dd.TryGetValue("accountId", out var b2) && b2 != null) return b2.ToString();
                if (dd.TryGetValue("id", out var id) && id != null) return id.ToString();
            }

            if (authRoot.TryGetValue("id", out var i) && i != null)
                return i.ToString();

            return null;
        }
    }
}

