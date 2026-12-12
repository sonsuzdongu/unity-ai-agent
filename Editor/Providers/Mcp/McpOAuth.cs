using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Providers.Mcp
{
    /// <summary>
    /// OAuth sign-in for remote MCP servers, as the MCP authorization spec describes it: the server names its authorization
    /// server (protected resource metadata), the plugin registers itself there (Dynamic Client Registration), the user signs
    /// in in the browser (authorization code + PKCE, answered on a loopback port), and the tokens stay on this computer
    /// (EditorPrefs, like the API keys). Access tokens are refreshed when they run out.
    /// </summary>
#if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
#endif
    public static class McpOAuth
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new ConcurrentDictionary<string, SemaphoreSlim>();

        /// <summary>What is kept per server; the tokens are as secret as an API key.</summary>
        sealed class Grant
        {
            public string ClientId, ClientSecret, TokenEndpoint, RevocationEndpoint, Resource, Scope;
            public string AccessToken, RefreshToken;
            public long ExpiresAt; // unix seconds; 0 = unknown
        }

        static string Slot(McpServerConfig config) => "mcp." + config.Name + ".oauth";

        static Grant Load(McpServerConfig config)
        {
            var json = AgentSettings.GetApiKey(Slot(config));
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonConvert.DeserializeObject<Grant>(json); }
            catch (JsonException) { return null; }
        }

        // EditorPrefs belong to the main thread, and requests run on workers: grants are read once on the main thread
        // (Preload, or the first look there) and kept here; saves update this copy at once and EditorPrefs on the main thread.
        static readonly Dictionary<string, Grant> Cache = new Dictionary<string, Grant>();

        static void Save(McpServerConfig config, Grant grant)
        {
            var slot = Slot(config);
            lock (Cache) Cache[slot] = grant;
            var json = grant == null ? null : JsonConvert.SerializeObject(grant);
            AgentRunner.OnMainThread(() => AgentSettings.SetApiKey(slot, json));
        }

        static Grant Current(McpServerConfig config)
        {
            var slot = Slot(config);
            lock (Cache)
                if (Cache.TryGetValue(slot, out var cached)) return cached;
            if (!AgentRunner.IsMainThread) return null;
            var loaded = Load(config);
            lock (Cache) Cache[slot] = loaded;
            return loaded;
        }

        /// <summary>Reads the stored grants (main thread) so requests on worker threads find them.</summary>
        public static void Preload(IEnumerable<McpServerConfig> configs)
        {
            foreach (var config in configs.Where(c => c.Remote)) Current(config);
        }

        public static bool SignedIn(McpServerConfig config)
        {
            var grant = Current(config);
            return grant != null && (!string.IsNullOrEmpty(grant.RefreshToken) || !string.IsNullOrEmpty(grant.AccessToken));
        }

        /// <summary>The token for the next request, refreshed first when it is about to run out; null without a sign-in.</summary>
        public static async Task<string> AccessToken(McpServerConfig config, CancellationToken ct)
        {
            var grant = Current(config);
            if (grant == null || string.IsNullOrEmpty(grant.AccessToken)) return null;
            if (grant.ExpiresAt > 0 && grant.ExpiresAt - 60 < DateTimeOffset.UtcNow.ToUnixTimeSeconds() && !string.IsNullOrEmpty(grant.RefreshToken))
                if (await Refresh(config, ct).ConfigureAwait(false)) grant = Current(config);
            return grant?.AccessToken;
        }

        /// <summary>Trades the refresh token for a new access token. False when there is none or the server refused it.</summary>
        public static async Task<bool> Refresh(McpServerConfig config, CancellationToken ct)
        {
            var gate = Locks.GetOrAdd(config.Name, _ => new SemaphoreSlim(1, 1));
            var before = Current(config)?.AccessToken;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var grant = Current(config);
                if (grant == null || string.IsNullOrEmpty(grant.RefreshToken)) return false;
                if (grant.AccessToken != before) return true; // another request refreshed it meanwhile
                var form = new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = grant.RefreshToken,
                    ["client_id"] = grant.ClientId,
                };
                if (!string.IsNullOrEmpty(grant.ClientSecret)) form["client_secret"] = grant.ClientSecret;
                if (!string.IsNullOrEmpty(grant.Resource)) form["resource"] = grant.Resource;
                JObject answer;
                try { answer = await PostForm(grant.TokenEndpoint, form, ct).ConfigureAwait(false); }
                catch (McpException) { return false; }
                Apply(grant, answer);
                Save(config, grant);
                return true;
            }
            finally { gate.Release(); }
        }

        static void Apply(Grant grant, JObject token)
        {
            grant.AccessToken = token.Value<string>("access_token");
            if (token.Value<string>("refresh_token") is string refresh && refresh.Length > 0) grant.RefreshToken = refresh;
            var seconds = token.Value<long?>("expires_in") ?? 0;
            grant.ExpiresAt = seconds > 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() + seconds : 0;
            if (token.Value<string>("scope") is string scope) grant.Scope = scope;
        }

        /// <summary>
        /// The whole sign-in: find the authorization server, register, open the browser, wait for the answer (5 minutes),
        /// trade the code for tokens. Call it from the main thread (it opens the browser). Returns a line for the status.
        /// </summary>
        public static async Task<string> SignIn(McpServerConfig config, CancellationToken ct)
        {
            // 1. Which authorization server, for which resource and scopes.
            var resourceMeta = await ProtectedResourceMetadata(config.Url, ct);
            var issuer = (resourceMeta?["authorization_servers"] as JArray)?.FirstOrDefault()?.ToString()
                         ?? new Uri(config.Url).GetLeftPart(UriPartial.Authority);
            var resource = resourceMeta?.Value<string>("resource") ?? config.Url;
            var server = await AuthorizationServerMetadata(issuer, ct);
            var authorize = server.Value<string>("authorization_endpoint") ?? throw new McpException("The authorization server names no authorization_endpoint.");
            var tokenEndpoint = server.Value<string>("token_endpoint") ?? throw new McpException("The authorization server names no token_endpoint.");
            var scopes = ((resourceMeta?["scopes_supported"] as JArray) ?? (server["scopes_supported"] as JArray) ?? new JArray())
                .Select(s => s.ToString()).Where(s => s != "openid").ToList();
            // Stay signed in: ask for a refresh token where the server offers one.
            var offered = (server["scopes_supported"] as JArray)?.Select(s => s.ToString()).ToList() ?? new List<string>();
            if (offered.Contains("offline_access") && !scopes.Contains("offline_access")) scopes.Add("offline_access");
            var scope = string.Join(" ", scopes);

            // 2. A loopback address for the browser to come back to.
            int port;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var redirect = $"http://127.0.0.1:{port}/callback";

            // 3. Register this editor as a public client (no secret), unless the server has a fixed client id.
            string clientId = config.OAuthClientId, clientSecret = null;
            if (string.IsNullOrEmpty(clientId))
            {
                var registration = server.Value<string>("registration_endpoint")
                                   ?? throw new McpException("The server needs a client id (it has no dynamic registration). Add it to the server's settings.");
                var registered = await PostJson(registration, new JObject
                {
                    ["client_name"] = "Sonsuzdongu AI Agent for Unity",
                    ["redirect_uris"] = new JArray(redirect),
                    ["grant_types"] = new JArray("authorization_code", "refresh_token"),
                    ["response_types"] = new JArray("code"),
                    ["token_endpoint_auth_method"] = "none",
                    ["scope"] = scope,
                }, ct);
                clientId = registered.Value<string>("client_id") ?? throw new McpException("The registration gave no client_id.");
                clientSecret = registered.Value<string>("client_secret");
            }

            // 4. PKCE and state, then the browser.
            var verifier = RandomText(48);
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var state = RandomText(24);
            var query = new Dictionary<string, string>
            {
                ["response_type"] = "code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirect,
                ["scope"] = scope,
                ["state"] = state,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["resource"] = resource,
            };
            var url = authorize + (authorize.Contains("?") ? "&" : "?") + string.Join("&", query.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));

            string code;
            using (var listener = new HttpListener())
            {
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                listener.Start();
                Application.OpenURL(url);
                code = await WaitForCode(listener, state, ct);
            }

            // 5. Code → tokens.
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirect,
                ["client_id"] = clientId,
                ["code_verifier"] = verifier,
                ["resource"] = resource,
            };
            if (!string.IsNullOrEmpty(clientSecret)) form["client_secret"] = clientSecret;
            var token = await PostForm(tokenEndpoint, form, ct);
            var grant = new Grant
            {
                ClientId = clientId,
                ClientSecret = clientSecret,
                TokenEndpoint = tokenEndpoint,
                RevocationEndpoint = server.Value<string>("revocation_endpoint"),
                Resource = resource,
                Scope = scope,
            };
            Apply(grant, token);
            if (string.IsNullOrEmpty(grant.AccessToken)) throw new McpException("The token answer had no access_token.");
            Save(config, grant);
            return string.IsNullOrEmpty(grant.RefreshToken) ? "signed in (until the token runs out)" : "signed in";
        }

        /// <summary>Forgets the tokens here and asks the server to revoke them (best effort).</summary>
        public static async Task SignOut(McpServerConfig config)
        {
            var grant = Current(config);
            Save(config, null);
            if (grant?.RevocationEndpoint == null) return;
            foreach (var (value, hint) in new[] { (grant.RefreshToken, "refresh_token"), (grant.AccessToken, "access_token") })
            {
                if (string.IsNullOrEmpty(value)) continue;
                var form = new Dictionary<string, string> { ["token"] = value, ["token_type_hint"] = hint, ["client_id"] = grant.ClientId };
                if (!string.IsNullOrEmpty(grant.ClientSecret)) form["client_secret"] = grant.ClientSecret;
                try { await PostForm(grant.RevocationEndpoint, form, CancellationToken.None); }
                catch (Exception) { /* the token expires anyway */ }
            }
        }

        static async Task<string> WaitForCode(HttpListener listener, string state, CancellationToken ct)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
            using (var link = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct))
            using (link.Token.Register(() => { try { listener.Stop(); } catch { /* closed */ } }))
            {
                while (true)
                {
                    HttpListenerContext context;
                    try { context = await listener.GetContextAsync(); }
                    catch (Exception) when (link.IsCancellationRequested)
                    {
                        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                        throw new McpException("No answer from the browser within 5 minutes.");
                    }
                    if (!context.Request.Url.AbsolutePath.EndsWith("/callback", StringComparison.Ordinal))
                    {
                        context.Response.StatusCode = 404;
                        context.Response.Close();
                        continue;
                    }
                    var q = context.Request.QueryString;
                    var error = q["error"];
                    var ok = error == null && q["state"] == state && !string.IsNullOrEmpty(q["code"]);
                    Respond(context, ok ? "Signed in. You can close this tab and go back to Unity."
                        : "Sign-in did not finish" + (error != null ? $": {WebUtility.HtmlEncode(error)} {WebUtility.HtmlEncode(q["error_description"] ?? "")}" : "."));
                    if (error != null) throw new McpException($"Sign-in refused: {error} {q["error_description"]}".Trim());
                    if (q["state"] != state) throw new McpException("Sign-in answer did not match this request (state).");
                    if (string.IsNullOrEmpty(q["code"])) throw new McpException("Sign-in answer had no code.");
                    return q["code"];
                }
            }
        }

        static void Respond(HttpListenerContext context, string text)
        {
            var html = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>AI Agent</title></head><body style=\"font-family:sans-serif;margin:3em\"><h2>{text}</h2></body></html>";
            var bytes = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        /// <summary>RFC 9728: from the 401's WWW-Authenticate header, else the well-known paths.</summary>
        static async Task<JObject> ProtectedResourceMetadata(string mcpUrl, CancellationToken ct)
        {
            var candidates = new List<string>();
            using (var request = new HttpRequestMessage(HttpMethod.Post, mcpUrl))
            {
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                request.Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"ping\"}", Encoding.UTF8, "application/json");
                try
                {
                    using (var response = await Http.SendAsync(request, ct))
                        foreach (var header in response.Headers.WwwAuthenticate)
                        {
                            var match = Regex.Match(header.Parameter ?? "", "resource_metadata=\"([^\"]+)\"");
                            if (match.Success) candidates.Add(match.Groups[1].Value);
                        }
                }
                catch (HttpRequestException) { /* try the well-known paths */ }
            }
            var uri = new Uri(mcpUrl);
            var origin = uri.GetLeftPart(UriPartial.Authority);
            candidates.Add(origin + "/.well-known/oauth-protected-resource" + uri.AbsolutePath.TrimEnd('/'));
            candidates.Add(origin + "/.well-known/oauth-protected-resource");
            foreach (var candidate in candidates.Distinct())
            {
                var json = await TryGetJson(candidate, ct);
                if (json?["authorization_servers"] != null) return json;
            }
            return null;
        }

        /// <summary>RFC 8414 metadata, with the OpenID path as the fallback.</summary>
        static async Task<JObject> AuthorizationServerMetadata(string issuer, CancellationToken ct)
        {
            var uri = new Uri(issuer);
            var origin = uri.GetLeftPart(UriPartial.Authority);
            var path = uri.AbsolutePath.TrimEnd('/');
            foreach (var candidate in new[]
                     {
                         origin + "/.well-known/oauth-authorization-server" + path,
                         origin + "/.well-known/openid-configuration" + path,
                         issuer.TrimEnd('/') + "/.well-known/openid-configuration",
                     }.Distinct())
            {
                var json = await TryGetJson(candidate, ct);
                if (json?["authorization_endpoint"] != null) return json;
            }
            throw new McpException($"Could not read the authorization server's settings at {issuer}.");
        }

        static async Task<JObject> TryGetJson(string url, CancellationToken ct)
        {
            try
            {
                using (var response = await Http.GetAsync(url, ct))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    return JObject.Parse(await response.Content.ReadAsStringAsync());
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is JsonException) { return null; }
        }

        static async Task<JObject> PostJson(string url, JObject body, CancellationToken ct)
        {
            using (var response = await Http.PostAsync(url, new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
                return await Answer(response).ConfigureAwait(false);
        }

        static async Task<JObject> PostForm(string url, Dictionary<string, string> form, CancellationToken ct)
        {
            using (var response = await Http.PostAsync(url, new FormUrlEncodedContent(form), ct).ConfigureAwait(false))
                return await Answer(response).ConfigureAwait(false);
        }

        static async Task<JObject> Answer(HttpResponseMessage response)
        {
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            JObject json = null;
            try { json = JObject.Parse(text); } catch (JsonException) { }
            if (!response.IsSuccessStatusCode || json == null)
            {
                var reason = json?.Value<string>("error_description") ?? json?.Value<string>("error") ?? (text.Length > 300 ? text.Substring(0, 300) : text);
                throw new McpException($"HTTP {(int)response.StatusCode}: {reason}");
            }
            return json;
        }

        static string RandomText(int bytes)
        {
            var data = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return Base64Url(data);
        }

        static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
