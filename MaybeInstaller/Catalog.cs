using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Maybe.Package;

namespace Maybe;

// Only plugins may carry a SemVer prerelease suffix. Host and runtime
// versions stay strictly numeric. Metadata is not part of the archive key.
internal sealed partial class PluginVersion : IComparable<PluginVersion>
{
    [GeneratedRegex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*)?\z",RegexOptions.CultureInvariant)]
    private static partial Regex Format();
    readonly Version core;
    readonly string[] labels;
    PluginVersion(Version core,string[] labels) {this.core=core;this.labels=labels;}
    static bool Numeric(string s)=>s.All(char.IsAsciiDigit);
    internal static PluginVersion Parse(string value)
    {
        if(value is {Length:>0 and <=96} && Format().IsMatch(value))
        {
            var parts=value.Split('-',2);
            string[] tags=parts.Length==1?[]:parts[1].Split('.');
            if(Version.TryParse(parts[0],out var core) &&
               !tags.Any(t=>t.Length>1 && t[0]=='0' && Numeric(t))) return new(core,tags);
        }
        throw new InvalidDataException("插件版本号格式错误。");
    }
    internal static bool IsPrerelease(string value)=>Parse(value).labels.Length!=0;

    public int CompareTo(PluginVersion? other)
    {
        if(other==null) return 1;
        int result=core.CompareTo(other.core);
        if(result!=0) return result;
        if(labels.Length==0 || other.labels.Length==0)
            return other.labels.Length.CompareTo(labels.Length);
        for(int i=0;i<Math.Min(labels.Length,other.labels.Length);i++)
        {
            string a=labels[i],b=other.labels[i];
            if(a==b) continue;
            bool na=Numeric(a), nb=Numeric(b);
            if(na!=nb) return na?-1:1;
            if(na && a.Length!=b.Length) return a.Length.CompareTo(b.Length);
            return string.CompareOrdinal(a,b);
        }
        return labels.Length.CompareTo(other.labels.Length);
    }
}

internal record RuntimeBuild(string Version,int Api,string Features,Host Host,long Bytes,string Sha256)
{
    public RuntimeStamp Stamp => new(Version,Api,Features,Host.Version,Host.Exe,Host.Gui,Host.Core);
}
internal record Catalog(int Schema, Entry[] Plugins,RuntimeBuild[] Runtimes);
internal record Entry(string Id,string Name,string Summary,string[] Details,string[] Help,Release[] Releases,
                      string Icon="package")
{
    public Release Latest => Releases.MaxBy(r=>PluginVersion.Parse(r.Manifest.Version))!;
    public string Supported => string.Join("、", Latest.Manifest.Hosts.Select(h=>"v"+h.Version));
}
internal record HostModule(int Bytes,string Sha256);
internal record Release(PackageInfo Manifest,long Bytes,string Sha256,Dictionary<string,HostModule>? Modules=null)
{
    // Remote catalogs cannot choose a local path.
    [System.Text.Json.Serialization.JsonIgnore] internal string? LocalFile {get;init;}
}
internal record SyncResult(Catalog Catalog,bool Offline,string? Warning);

internal static partial class CatalogRules
{
    [GeneratedRegex(@"^[a-z][a-z0-9_-]{0,47}\z")] private static partial Regex Slug();
    [GeneratedRegex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z")] private static partial Regex Semver();
    [GeneratedRegex(@"^[0-9A-F]{64}\z")] private static partial Regex Digest();
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Device();

    static void Need(bool valid)
    {
        if(!valid) throw new InvalidDataException("插件目录格式错误或包含不安全的路径。");
    }
    static void CheckVersion(string v) => Need(Semver().IsMatch(v) && Version.TryParse(v,out _));
    static void CheckText(string v) => Need(!string.IsNullOrWhiteSpace(v) && v.Length<1024 && !v.Any(char.IsControl));
    static void CheckPath(string key,bool asset)
    {
        var parts=key.Split('/');
        Need(key.Length<=220 && parts.Length is >=2 and <=16);
        foreach(var part in parts)
            Need(part.Length>0 && part.Trim()==part && !part.EndsWith('.') && !Device().IsMatch(part)
                && part.IndexOfAny(Path.GetInvalidFileNameChars())<0 && !part.Contains('\\') && !part.Contains(':'));
        if(asset) Need(!new[]{"backup",Marker}.Contains(parts[0],StringComparer.OrdinalIgnoreCase));
    }
    internal static Catalog Parse(byte[] data)
    {
        if(data.Length is 0 or >4194304) throw new InvalidDataException("插件目录大小异常。");
        var catalog=JsonSerializer.Deserialize<Catalog>(data) ?? throw new InvalidDataException("目录为空。");
        Need(catalog.Schema==1 && catalog.Plugins.Length is >0 and <=256);
        Need(catalog.Runtimes is {Length:>0 and <=512});
        var identities=new HashSet<(string,string)>();
        foreach(var r in catalog.Runtimes)
        {
            CheckVersion(r.Version);
            CheckVersion(r.Host.Version);
            Need(r.Api==Extension.Current && RuntimeNeed.ValidList(r.Features) &&
                r.Bytes is >0 and <=100_000_000 && Digest().IsMatch(r.Sha256) &&
                identities.Add((r.Host.Version,r.Version)));
            var h=r.Host;
            Need(h.StockGui!=h.Gui && h.StockCore!=h.Core);
            foreach(var hash in new[]{h.Exe,h.StockGui,h.StockCore,h.Gui,h.Core}) Need(Digest().IsMatch(hash));
        }
        foreach(var g in catalog.Runtimes.GroupBy(r=>r.Host.Version))
            Need(g.Select(r=>(r.Host.Exe,r.Host.StockCore,r.Host.StockGui)).Distinct().Count()==1);
        foreach(var g in catalog.Runtimes.GroupBy(r=>r.Host.Exe))
            Need(g.Select(r=>r.Host.Version).Distinct().Count()==1);
        var ids=new HashSet<string>();
        foreach(var plugin in catalog.Plugins)
        {
            ValidateEntry(plugin,catalog.Runtimes);
            Need(ids.Add(plugin.Id));
        }
        return catalog;
    }

    internal static void ValidateEntry(Entry plugin,RuntimeBuild[] runtimes)
    {
        Need(Slug().IsMatch(plugin.Id) && !Device().IsMatch(plugin.Id)
            && !plugin.Id.StartsWith("transaction-") && !plugin.Id.StartsWith("preserved-"));
        CheckText(plugin.Name); CheckText(plugin.Summary);
        Need(plugin.Releases.Length is >0 and <=128 && plugin.Details.Length is >0 and <=12 && plugin.Help.Length<=20);
        foreach(var line in plugin.Details.Concat(plugin.Help)) CheckText(line);
        var versions=new HashSet<string>();
        foreach(var r in plugin.Releases)
        {
            var info=r.Manifest;
            // The rank plugin ships its own CPU model and OCR runtime.
            long limit=plugin.Id=="protocolrank" ? 245_000_000 : 100_000_000;
            Need(info.Id==plugin.Id && versions.Add(info.Version) && r.Bytes>0 && r.Bytes<=limit && Digest().IsMatch(r.Sha256));
            _=PluginVersion.Parse(info.Version);
            var hosts=new HashSet<string>();
            var builds=new HashSet<string>();
            Need(info.Runtime!=null && info.Extension?.Api==Extension.Current && info.Extension.Valid()
                && info.Builds is {Length:>0} && info.Hosts==null);
            CheckVersion(info.Runtime!.Minimum);
            Need(RuntimeNeed.ValidList(info.Runtime.Features));
            var supported=new List<Host>();
            foreach(var version in info.Builds!.Concat(r.Modules?.Keys.AsEnumerable()??[]))
            {
                CheckVersion(version);
                if(r.Modules?.TryGetValue(version,out var module)==true)
                {
                    Need(module.Bytes is >0 and <=16777216 && Digest().IsMatch(module.Sha256));
                    Need(!info.Resources.ContainsKey(Extension.Module(version)));
                }
                var provider=runtimes.FirstOrDefault(b=>b.Host.Version==version &&
                    b.Stamp.Supports(info.Extension!,info.Runtime));
                Need(provider!=null);
                var h=provider!.Host;
                supported.Add(h with {Gui=h.StockGui,Core=h.StockCore});
            }
            int pos=Array.IndexOf(plugin.Releases,r);
            info=info with {Hosts=supported.ToArray()};
            plugin.Releases[pos]=r with {Manifest=info};
            Need(info.Hosts.Length>0 && info.Resources.Count<=4096);
            foreach(var h in info.Hosts)
            {
                CheckVersion(h.Version);
                Need(hosts.Add(h.Version) && builds.Add(h.Exe));
                foreach(var hash in new[]{h.Exe,h.StockGui,h.StockCore,h.Gui,h.Core}) Need(Digest().IsMatch(hash));
                Need(info.Resources.ContainsKey(Extension.Module(h.Version)) || r.Modules?.ContainsKey(h.Version)==true);
            }
            foreach(var group in new[]{info.Resources,info.Baseline})
            {
                var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var (key,hash) in group)
                {
                    CheckPath(key,ReferenceEquals(group,info.Resources));
                    if(ReferenceEquals(group,info.Resources))
                        Need(!new[]{Gui,Core}.Contains(Path.GetFileName(key),StringComparer.OrdinalIgnoreCase));
                    Need(paths.Add(key) && Digest().IsMatch(hash));
                }
            }
        }

    }
}

internal sealed partial class Store
{
    internal static readonly string Local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"maamaybeuseless","store-v2");
    const string Repo="LoidInfinity/Maa-Maybe-Useless";
    internal readonly string Root;
    readonly HttpClient client;
    static readonly HttpClient Shared=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=Timeout.InfiniteTimeSpan};
    public Store(string? root=null,HttpClient? http=null) {Root=root??Local;client=http??Shared;}
    public bool FromDisk {get;init;}
    public Catalog? Current {get;private set;}
    public static Store Default()
    {
#if LOCAL_PREVIEW
        return new Store(Path.Combine(AppContext.BaseDirectory,"local-plugins")){FromDisk=true};
#else
        return new Store();
#endif
    }
    string Index=>Path.Combine(Root,"catalog.json");
    internal string Archive(Release r)=>r.LocalFile??(FromDisk?Path.Combine(Root,"packages-v1",r.Manifest.Id,r.Manifest.Version+".zip"):Path.Combine(Root,r.Sha256+".zip"));
    public Catalog? Cached()
    {
        try { return Current=new FileInfo(Index).Length<=4194304? CatalogRules.Parse(File.ReadAllBytes(Index)):null; }
        catch(Exception) { return null; }
    }

    async Task<byte[]> Get(string path,int limit,int seconds,Action<int>? progress,CancellationToken stop)
    {
        string[] endpoints=[
            $"https://raw.githubusercontent.com/{Repo}/plugins/{path}",
            $"https://api.github.com/repos/{Repo}/contents/{path}?ref=plugins"
        ];
        for(int i=0;;i++)
        {
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                var token=timeout.Token;
                using var request=new HttpRequestMessage(HttpMethod.Get,endpoints[i]);
                request.Headers.UserAgent.ParseAdd("MMU/0.2.1");
                request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>limit) throw new InvalidDataException("下载文件大于目录标注的大小。");
                using var input=await response.Content.ReadAsStreamAsync(token);
                using var memory=new MemoryStream();
                var buf=new byte[81920];
                int count,last=-1;
                while((count=await input.ReadAsync(buf,token))!=0)
                {
                    if(memory.Length+count>limit) throw new InvalidDataException("下载文件超过大小限制。");
                    memory.Write(buf,0,count);
                    var now=(int)(100*memory.Length/limit);
                    if(now!=last){last=now;progress?.Invoke(now);}
                }
                return memory.ToArray();
            }
            catch(Exception e) when(i==0 && !stop.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or IOException) {}
        }
    }
    void Save(string name,byte[] data)
    {
        Directory.CreateDirectory(Root);
        var temp=Path.Combine(Root,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var file=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(data);file.Flush(true);
            }
            File.Move(temp,name,true);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    public async Task<SyncResult> Sync(CancellationToken stop=default)
    {
        var result=await SyncBase(stop);
        var combined=IncludeLocal(result.Catalog,stop);
        Current=combined;
        return result with {Catalog=combined};
    }

    async Task<SyncResult> SyncBase(CancellationToken stop)
    {
        if(FromDisk) return new(Cached()??throw new InvalidDataException("本地插件目录缺失或格式异常。"),false,null);
        try
        {
            var data=await Get("catalog-v2.json",4194304,16,null,stop);
            var catalog=CatalogRules.Parse(data);
            Save(Index,data);
            Current=catalog;
            return new(catalog,false,null);
        }
        catch(Exception e) when(!stop.IsCancellationRequested)
        {
            if(Cached() is {} previous) return new(previous,true,e.Message);
            throw new IOException("无法获取 GitHub 插件目录，且本机无有效缓存。请检查网络后重试。",e);
        }
    }
    // Keep large models off the catalog branch. The tag and asset are derived
    // from the validated version, never from an arbitrary URL in the index.
    async Task FetchRank(Release release,string path,Action<int>? progress,CancellationToken stop)
    {
        string version=release.Manifest.Version;
        PluginVersion.Parse(version);
        string tag="protocolrank-v"+version;
        Uri url=new($"https://github.com/{Repo}/releases/download/{tag}/{tag}.zip");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token=timeout.Token;
        Directory.CreateDirectory(Root);
        string temp=Path.Combine(Root,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            for(int hop=0;hop<=3;hop++)
            {
                using var request=new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.UserAgent.ParseAdd("MMU/0.2.1");
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
                if(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or
                   HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther)
                {
                    var next=response.Headers.Location;
                    if(next is not {IsAbsoluteUri:true} || next.Scheme!="https" || !next.IsDefaultPort ||
                       next.UserInfo.Length!=0 || next.IdnHost is not ("release-assets.githubusercontent.com" or
                       "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                        throw new InvalidDataException("插件下载重定向到了未经允许的地址。");
                    url=next;
                    continue;
                }
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength is long length && length!=release.Bytes)
                    throw new InvalidDataException("插件附件大小与目录不符。");
                using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                await using(var input=await response.Content.ReadAsStreamAsync(token))
                await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
                {
                    byte[] chunk=new byte[81920];
                    int count,last=-1;
                    long done=0;
                    while((count=await input.ReadAsync(chunk,token))>0)
                    {
                        done+=count;
                        if(done>release.Bytes) throw new InvalidDataException("插件附件超过目录标注的大小。");
                        hash.AppendData(chunk,0,count);
                        await file.WriteAsync(chunk.AsMemory(0,count),token);
                        int now=(int)(100*done/release.Bytes);
                        if(now!=last){last=now;progress?.Invoke(now);}
                    }
                    if(done!=release.Bytes || Convert.ToHexString(hash.GetHashAndReset())!=release.Sha256)
                        throw new InvalidDataException("插件附件大小或 SHA-256 不符，已取消操作。");
                    await file.FlushAsync(token);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp,path,true);
                return;
            }
            throw new InvalidDataException("插件地址重定向次数过多。");
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    public async Task Fetch(Release release,Action<int>? progress=null,CancellationToken stop=default)
    {
        var path=Archive(release);
        var info=release.Manifest;
        if(release.LocalFile!=null) Inspection.RejectLink(path);
        if(File.Exists(path) && new FileInfo(path).Length==release.Bytes && Hash(path)==release.Sha256) return;
        if(release.LocalFile!=null) throw new InvalidDataException("本地 ZIP 已移走或内容有变，请刷新插件目录。");
        if(FromDisk) throw new InvalidDataException("本地插件包缺失或 SHA-256 校验失败。");
        if(info.Id=="protocolrank")
        {
            await FetchRank(release,path,progress,stop);
            return;
        }
        var data=await Get($"packages-v1/{info.Id}/{info.Version}.zip",(int)release.Bytes,180,progress,stop);
        if(data.Length!=release.Bytes || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))!=release.Sha256)
            throw new InvalidDataException("插件包大小或 SHA-256 不符，已取消操作。请同步目录后重试。");
        Save(path,data);
    }
}
