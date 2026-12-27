using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace Maybe;

public partial class App : Application {}

internal sealed class FakeGitHub(Func<Uri,HttpResponseMessage> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        return Task.FromResult(reply(request.RequestUri!));
    }
}

internal static class Program
{
    const string api="https://api.github.com/repos/LoidInfinity/Maa-Maybe-Useless/releases?per_page=100";
    static HttpResponseMessage Data(byte[] bytes) => new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
    static HttpResponseMessage Redirect(string url)
    {
        var response=new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location=new Uri(url);
        return response;
    }
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static byte[] Zip(byte[] exe,string? extra=null)
    {
        using var bytes=new MemoryStream();
        using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
        {
            void Add(string key,byte[] data)
            {
                using var file=zip.CreateEntry(key,CompressionLevel.NoCompression).Open();
                file.Write(data);
            }
            Add("MMU/MMU.exe",exe);
            Add("MMU/LICENSE",[1]);
            Add("MMU/使用说明.txt",[2]);
            if(extra!=null) Add(extra,[3]);
        }
        return bytes.ToArray();
    }

    static FrameworkUpdate Update(byte[] archive) => new("0.2.1",true,"MMU v0.2.1","test",archive.Length,Hash(archive));
    static object Item(FrameworkUpdate u,string? url=null,bool draft=false,bool sidecar=false,
                       string? tag=null,string? digest=null)
    {
        var assets=new List<object> {new {
            name=u.FileName,browser_download_url=url??u.DownloadUrl,size=u.Bytes,state="uploaded",
            digest=digest??(u.Digest==null?null:"sha256:"+u.Digest.ToLowerInvariant())
        }};
        if(sidecar)assets.Add(new {name=u.FileName+".sha256",state="uploaded",browser_download_url=u.DownloadUrl+".sha256"});
        return new { tag_name=tag??"v"+u.Version,prerelease=u.Prerelease, draft, assets, name=u.Title, body=u.Notes };
    }
    static Task<FrameworkUpdate?> Index(params object[] releases)
    {
        var handler=new FakeGitHub(uri=>uri.AbsoluteUri==api
            ?Data(JsonSerializer.SerializeToUtf8Bytes(releases)):throw new Exception(uri.ToString()));
        return SelfUpdate.CheckAsync(new HttpClient(handler),default);
    }
    static void Check(bool ok,string description)
    {
        if(!ok) throw new Exception(description);
        Console.WriteLine("OK "+description);
    }
    static async Task Reject(Func<Task> action,string description)
    {
        try {await action();}
        catch(Exception e) when(e is IOException or InvalidDataException or OperationCanceledException)
        { Check(true,description); return; }
        throw new Exception("Unexpected success: "+description);
    }

    [STAThread]
    static int Main(string[] args)
    {
        string cwd=AppContext.BaseDirectory;
        switch(args.FirstOrDefault())
        {
            case "verify": Verify(args[1]).GetAwaiter().GetResult(); return 0;
            case "update":
                byte[] zip=Zip(File.ReadAllBytes(args[1]));
                var info=Update(zip);
                using(var client=new HttpClient(new FakeGitHub(url=>url.AbsoluteUri==info.DownloadUrl
                    ?Data(zip):throw new Exception(url.ToString()))))
                    SelfUpdate.InstallAsync(client,info,null,default).GetAwaiter().GetResult();
                return 0;
            case SelfUpdate.ApplySwitch: return new App().Run();
            case SelfUpdate.FinishSwitch:
                if(File.Exists(Path.Combine(cwd,"simulate-failure"))) return 52;
                // Exercise the production WPF startup event without displaying a UI.
                var app=new App();
                app.Startup+=(_,_)=>{
                    var window=new Window {Width=1, Height=1, Opacity=0, ShowInTaskbar=false, ShowActivated=false};
                    window.Show();
                    app.Dispatcher.BeginInvoke(DispatcherPriority.SystemIdle,new Action(()=>{
                        if(Directory.EnumerateDirectories(cwd,".mmu-update-*").Any()) app.Shutdown(53);
                        else
                        {
                            File.WriteAllText(Path.Combine(cwd,"done"),SelfUpdate.CurrentVersion);
                            app.Shutdown();
                        }
                    }));
                };
                return app.Run();
            case SelfUpdate.RestoreSwitch:
                if(!SelfUpdate.Finish(args)) return 54;
                File.WriteAllText(Path.Combine(cwd,"done"),SelfUpdate.CurrentVersion);
                return 0;
            default: return 55;
        }
    }

    static async Task FeedChecks(FrameworkUpdate u,byte[] zip,string folder)
    {
        int calls=0;
        string atom=SelfUpdate.Repository+"/releases.atom";
        byte[] Feed(string link)=>Encoding.UTF8.GetBytes(
            $"<feed xmlns='http://www.w3.org/2005/Atom'><entry><link href='{link}'/><title>MMU</title>"+
            "<content type='html'>&lt;p&gt;更新说明&lt;/p&gt;</content></entry></feed>");
        byte[] content=Feed(SelfUpdate.Repository+"/releases/tag/v0.1.0");
        using var client=new HttpClient(new FakeGitHub(url=>{
            if(url.AbsoluteUri==api)
            {
                calls++;
                var limited=new HttpResponseMessage(HttpStatusCode.Forbidden);
                limited.Headers.Add("X-RateLimit-Remaining","0");
                limited.Headers.Add("X-RateLimit-Reset",DateTimeOffset.UtcNow.AddMinutes(35).ToUnixTimeSeconds().ToString());
                return limited;
            }
            if(url.AbsoluteUri==atom) return Data(content);
            if(url.AbsoluteUri==u.DownloadUrl+".sha256") return Data(Encoding.ASCII.GetBytes(u.Digest+"  "+u.FileName));
            if(url.AbsoluteUri==u.DownloadUrl) return Data(zip);
            throw new InvalidOperationException("unapproved route");
        }));
        Check(await SelfUpdate.CheckAsync(client,default)==null,"rate limited API falls back to published tags");
        content=Feed(u.ReleaseUrl);
        var result=await SelfUpdate.CheckAsync(client,default);
        Check(result is {FromFeed:true} && calls==1 && result.Digest==u.Digest &&
              result.Bytes==u.Bytes && result.Notes=="更新说明","cooldown skips API, validates checksum and length");
        await SelfUpdate.Download(client,result!,folder,null,default);
        Check(File.Exists(Path.Combine(folder,"MMU.exe")),"verified installation candidate from Atom");
        content=Feed("https://example.invalid/releases/tag/v0.9.9");
        await Reject(()=>SelfUpdate.CheckAsync(client,default),"foreign feed ignored");
        content=Feed(SelfUpdate.Repository+"/releases/tag/protocolrank-v1.0.0-beta.1");
        await Reject(()=>SelfUpdate.CheckAsync(client,default),"plugin-only feed never claims MMU is current");
        Check(calls==1,"no API attempts before reset");
    }

    static async Task Verify(string newer)
    {
        string root=Directory.CreateTempSubdirectory("MMU-Update-QA-").FullName;
        string NewFolder()=>Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        var original=Environment.ProcessPath!;
        byte[] old=File.ReadAllBytes(original),next=File.ReadAllBytes(newer),zip=Zip(next);
        var u=Update(zip);
        await FeedChecks(u,zip,NewFolder());
        Check(SelfUpdate.CurrentVersion=="0.2.0" && FileVersionInfo.GetVersionInfo(newer).ProductVersion==u.Version,
              "isolated versions");
        Check(await Index(Item(u with {Version="0.2.0"}),Item(u with {Version="0.1.0"}),
              Item(u,draft:true),Item(u,tag:"v0.3.0-beta.2"),Item(u,tag:"plugin-protocolrank-v1.0.0-beta.1"))==null,
              "ignore drafts, plugin releases, malformed tags, older and same version");
        var selected=await Index(Item(u),Item(u with {Version="0.2.10"}),Item(u with {Version="0.2.9"}));
        Check(selected?.Version=="0.2.10" && selected.Prerelease,"numeric version order and GitHub prerelease flag");
        Check((await Index(Item(u with {Prerelease=false})))?.Prerelease==false,"stable release");
        await Reject(()=>Index(Item(u,"https://example.invalid/other.exe")),"foreign asset refused");
        await Reject(()=>Index(Item(u with {Digest=null})),"metadata without digest refused");
        await Reject(()=>Index(Item(u,digest:"sha256:00")),"malformed digest refused");
        await Reject(()=>Index(Item(u with {Bytes=long.MaxValue})),"oversized asset refused");
        var noDigest=(await Index(Item(u with {Digest=null},sidecar:true)))!;
        string good=NewFolder();
        using(var client=new HttpClient(new FakeGitHub(uri=>uri.AbsoluteUri switch
        {
            var h when h==u.DownloadUrl+".sha256" => Data(Encoding.ASCII.GetBytes(u.Digest+"  "+u.FileName+"\n")),
            var h when h==u.DownloadUrl => Redirect("https://release-assets.githubusercontent.com/asset"),
            "https://release-assets.githubusercontent.com/asset" => Data(zip),
            _=>throw new Exception(uri.ToString())
        }))) await SelfUpdate.Download(client,noDigest,good,null,default);
        Check(File.ReadAllBytes(Path.Combine(good,"MMU.exe")).SequenceEqual(next) && Directory.GetFiles(good).Length==1,
              "sidecar, authorized redirect, nested MMU.exe and temporary ZIP removal");
        Task Download(FrameworkUpdate release,HttpResponseMessage reply,CancellationToken stop=default)
            => SelfUpdate.Download(new HttpClient(new FakeGitHub(_=>reply)),release,NewFolder(),null,stop);
        await Reject(()=>Download(noDigest,Data(Encoding.ASCII.GetBytes(u.Digest+"  unknown.zip"))),"sidecar scope");
        await Reject(()=>Download(u,Redirect("https://release-assets.githubusercontent.com.invalid/x")),"foreign redirect");
        await Reject(()=>Download(u,Redirect("http://release-assets.githubusercontent.com/x")),"downgrade to HTTP");
        await Reject(()=>Download(u with {Bytes=u.Bytes-1},Data(zip)),"size exceeded");
        await Reject(()=>Download(u with {Bytes=u.Bytes+1},Data(zip)),"truncated download");
        await Reject(()=>Download(u with {Version="0.1.0"},Data(zip)),"downgrade");
        await Reject(()=>Download(u with {Version="../x"},Data(zip)),"invalid tag path");
        await Reject(()=>Download(u with {Digest=new string('A',64)},Data(zip)),"digest mismatch");
        await Reject(()=>Download(u,Data(zip),new CancellationToken(true)),"cancel");
        foreach(string extra in new[]{"MMU/../file","MMU/MMU.exe","MMU/plugin.zip","MMU/Evil.dll"})
        {
            byte[] invalid=Zip(next,extra);
            await Reject(()=>Download(Update(invalid),Data(invalid)),"forbidden archive entry "+extra);
        }
        byte[] wrong=Zip(old);
        await Reject(()=>Download(Update(wrong),Data(wrong)),"wrong executable version");

        foreach(bool rollback in new[]{false,true})
        {
            string dir=NewFolder(),target=Path.Combine(dir,"MMU.exe"),done=Path.Combine(dir,"done");
            File.Copy(original,target);
            if(rollback) File.WriteAllText(Path.Combine(dir,"simulate-failure"),"");
            string plugins=Directory.CreateDirectory(Path.Combine(dir,"local-plugins")).FullName;
            string settings=Path.Combine(dir,"settings.json"),manifest=Path.Combine(plugins,"catalog.json");
            File.WriteAllText(settings,"test-settings");
            File.WriteAllText(manifest,"test-plugins");
            using var host=Process.Start(new ProcessStartInfo(target){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir,ArgumentList={"update",newer},
                RedirectStandardError=true
            })!;
            var errors=host.StandardError.ReadToEndAsync();
            if(host.WaitForExit(55_000) && host.ExitCode!=0) Console.Error.WriteLine(await errors);
            Check(host.HasExited && host.ExitCode==0,"isolated parent handed off");
            Check(SpinWait.SpinUntil(()=>File.Exists(done) && new FileInfo(done).Length>0,60_000),
                "isolated launcher returned "+dir);
            Check(File.ReadAllText(done)==(rollback?"0.2.0":"0.2.1") &&
                  File.ReadAllBytes(target).SequenceEqual(rollback?old:next),
                  rollback?"failed launch rolled back and restarted old version":"verified upgrade restarted new version");
            Check(File.ReadAllText(settings)=="test-settings" && File.ReadAllText(manifest)=="test-plugins" &&
                !Directory.EnumerateDirectories(dir,".mmu-update-*").Any(),"settings, plugins and cleanup");
        }
        // Only remove this test run's private temporary directory.
        if(!SpinWait.SpinUntil(()=>{
            try {Directory.Delete(root,true);return true;}
            catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        },5000)) throw new IOException(root);
    }
}
