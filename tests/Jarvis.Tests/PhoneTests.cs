using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Planning;
using Jarvis.Service;

namespace Jarvis.Tests;

/// <summary>The real worker code and the phone page's own encryption, run locally by Node. Cloudflare itself is not involved.</summary>
public class PhoneTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-phone-" + Guid.NewGuid().ToString("n")); readonly Kernel k; readonly Connectors n; readonly string _root = Root(), _url; Process? _node; readonly string _key; readonly Box _box;
    static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (d != null && !File.Exists(Path.Combine(d.FullName, "jarvis.root"))) d = d.Parent; return d!.FullName; }
    public PhoneTests()
    {
        k = new(_dir, minds: _ => [new Scripted("local")]); n = k.Connectors = new(k); var t = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); t.Start(); var port = ((IPEndPoint)t.LocalEndpoint).Port; t.Stop(); _url = $"http://localhost:{port}";
        var p = Json.Element(n.Get<Phone>().Pair(_url)); _key = p.Str("link")!.Split("#k=")[1]; _box = new(Box.Raw(_key)); _node = Start(Path.Combine(_root, "cloud", "serve.mjs"), port.ToString(), p.Str("pcHash")!, p.Str("phoneHash")!); Assert.StartsWith("ready", _node.StandardOutput.ReadLine());
    }
    public void Dispose() { try { _node?.Kill(true); } catch (InvalidOperationException) { } k.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }
    static Process Start(params string[] a) { var i = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 }; foreach (var x in a) i.ArgumentList.Add(x); return Process.Start(i)!; }
    string FromPhone(object? item, string? key = null) { using var p = Start(Path.Combine(_root, "tests", "phone.mjs"), _url, key ?? _key, item == null ? "-" : Json.Write(item)); var s = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return s.Trim(); }
    async Task<HttpResponseMessage> Http(HttpMethod m, string path, string? token, object? body = null) { using var h = new HttpClient(); var q = new HttpRequestMessage(m, _url + path); if (token != null) q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); if (body != null) q.Content = new StringContent(body as string ?? Json.Write(body), Encoding.UTF8, "application/json"); return await h.SendAsync(q); }

    [Fact] public async Task The_phone_sees_the_day_and_its_task_reaches_the_pc_once()
    {
        k.Work.Add("Film the intro", due: k.Clock.Now.AddDays(1)); await n.SyncAll(true); Assert.Equal("connected", n.State("phone")); Assert.Contains("Film the intro", FromPhone(null));
        var raw = await (await Http(HttpMethod.Get, "/v1/snapshot", _box.Phone)).Content.ReadAsStringAsync(); Assert.DoesNotContain("Film", raw);
        var item = new { id = Guid.NewGuid().ToString(), kind = "task", text = "buy batteries tomorrow", at = 1 }; FromPhone(item); await n.SyncAll(true); FromPhone(item); await n.SyncAll(true); Assert.Single(k.Work.All(), t => t.Title == "Buy batteries"); Assert.Contains(k.Work.All(), t => t.Title == "Buy batteries" && t.Due != null);
        FromPhone(new { id = Guid.NewGuid().ToString(), kind = "done", task = k.Work.All().First(t => t.Title == "Film the intro").Id }); await n.SyncAll(true); Assert.DoesNotContain(k.Work.All(), t => t.Title == "Film the intro"); Assert.Contains("Buy batteries", FromPhone(null));
    }

    [Fact] public async Task Strangers_and_wrong_roles_are_turned_away()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Http(HttpMethod.Get, "/v1/snapshot", null)).StatusCode); Assert.Equal(HttpStatusCode.Unauthorized, (await Http(HttpMethod.Get, "/v1/snapshot", new string('a', 43))).StatusCode); Assert.Equal(HttpStatusCode.Forbidden, (await Http(HttpMethod.Put, "/v1/snapshot", _box.Phone, new { seq = 9, box = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http(HttpMethod.Get, "/v1/inbox", _box.Phone)).StatusCode); Assert.Equal(HttpStatusCode.BadRequest, (await Http(HttpMethod.Post, "/v1/inbox", _box.Phone, new { id = "short", box = "x" })).StatusCode); Assert.Equal(HttpStatusCode.BadRequest, (await Http(HttpMethod.Post, "/v1/inbox", _box.Phone, new { id = "long-enough", box = new string('a', 300000) })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Http(HttpMethod.Get, "/../worker.js", null)).StatusCode); Assert.Contains("default-src 'none'", (await Http(HttpMethod.Get, "/", null)).Headers.GetValues("content-security-policy").First());
    }

    [Fact] public async Task A_forged_or_moved_message_is_refused_and_powerful_requests_do_not_exist()
    {
        var other = new Box(RandomNumberGenerator.GetBytes(32)); await Http(HttpMethod.Post, "/v1/inbox", _box.Phone, new { id = "forged-one", box = other.Seal("inbox:forged-one", new { kind = "task", text = "Forged" }) }); await Http(HttpMethod.Post, "/v1/inbox", _box.Phone, new { id = "moved-item", box = _box.Seal("inbox:another-id", new { kind = "task", text = "Moved" }) }); await Http(HttpMethod.Post, "/v1/inbox", _box.Phone, new { id = "open-an-app", box = _box.Seal("inbox:open-an-app", new { kind = "open", text = "calc" }) });
        await n.SyncAll(true); Assert.Empty(k.Work.All()); Assert.Equal("""{"items":[]}""", await (await Http(HttpMethod.Get, "/v1/inbox", _box.Pc)).Content.ReadAsStringAsync());
    }

    [Fact] public async Task An_old_snapshot_cannot_replace_a_new_one_and_unpairing_wipes_the_node()
    {
        await n.SyncAll(true); Assert.Equal(HttpStatusCode.Conflict, (await Http(HttpMethod.Put, "/v1/snapshot", _box.Pc, new { seq = 1, box = "b2xk" })).StatusCode); await n.Get<Phone>().Unpair(default); Assert.Equal("status 404", FromPhone(null)); await n.SyncAll(true); Assert.Equal("setup", n.State("phone")); Assert.Throws<ArgumentException>(() => n.Get<Phone>().Pair("http://example.com"));
    }
}
