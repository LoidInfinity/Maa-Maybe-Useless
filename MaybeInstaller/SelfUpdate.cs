using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maybe;

internal sealed record FrameworkUpdate(string Version, bool Prerelease, string Title, string Notes,
                                        long Bytes, string? Digest)
{
    internal bool FromFeed {get;init;}
    public string ReleaseUrl => SelfUpdate.Repository+"/releases/tag/v"+Version;
    internal string FileName => $"MMU-v{Version}-win-x64.zip";
    internal string DownloadUrl => SelfUpdate.Repository+"/releases/download/v"+Version+"/"+FileName;
}

// The framework has a separate, fixed release source. Plugin manifests cannot
// supply executable URLs, command lines or target paths to this updater.
internal static partial class SelfUpdate
{
    const string Slug="LoidInfinity/Maa-Maybe-Useless";
    internal const string Repository="https://github.com/"+Slug;
    const string Api="https://api.github.com/repos/"+Slug+"/releases?per_page=100";
    const int MaxSize=256*1024*1024;
    static readonly HttpClient GitHub=new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=Timeout.InfiniteTimeSpan };
    internal static string CurrentVersion => typeof(SelfUpdate).Assembly.GetName().Version!.ToString(3);

    internal static Task<FrameworkUpdate?> CheckAsync(CancellationToken token=default)
        => CheckAsync(GitHub, token);

    static bool Canonical(string version) =>
        Version.TryParse(version,out var parsed) && parsed.Revision==-1 && parsed.Build>=0 &&
        parsed.ToString(3)==version;

    static string? Field(JsonElement element,string field) =>
        element.TryGetProperty(field,out var value) && value.ValueKind==JsonValueKind.String
        ? value.GetString() : null;

    internal static FrameworkUpdate? SelectRelease(Stream index)
    {
        using var json=JsonDocument.Parse(index);
        FrameworkUpdate? best=null;
        var current=Version.Parse(CurrentVersion);
        foreach(var item in json.RootElement.EnumerateArray())
        {
            string? tag=Field(item,"tag_name");
            if(tag is not ['v', ..] || !Canonical(tag[1..]) || Version.Parse(tag[1..])<=current ||
               !item.TryGetProperty("draft",out var draft) || draft.ValueKind!=JsonValueKind.False ||
               !item.TryGetProperty("assets",out var assets) || assets.ValueKind!=JsonValueKind.Array) continue;
            var release=new FrameworkUpdate(tag[1..],item.GetProperty("prerelease").GetBoolean(),
                Field(item,"name")??tag,Field(item,"body")??"",0,null);

            // Rebuild the URL from the version, even if an API response is malformed.
            JsonElement? asset=null;
            bool sidecar=false;
            foreach(var file in assets.EnumerateArray())
            {
                string? name=Field(file,"name");
                if(Field(file,"state")!="uploaded") continue;
                if(name==release.FileName+".sha256" && Field(file,"browser_download_url")==release.DownloadUrl+".sha256")
                    sidecar=true;
                if(name!=release.FileName) continue;
                if(asset!=null || Field(file,"browser_download_url")!=release.DownloadUrl)
                    throw new InvalidDataException("MMU 更新附件地址异常或存在同名附件。");
                asset=file;
            }
            if(asset is not {} package) continue;
            long size=package.GetProperty("size").GetInt64();
            string? digest=Field(package,"digest");
            if(size is <=0 or >MaxSize)
                throw new InvalidDataException("MMU 更新包大小异常。");
            if(digest!=null && !Regex.IsMatch(digest,@"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException("MMU 更新包校验信息无效。");
            if(digest==null && !sidecar)
                throw new InvalidDataException("此版本没有提供 SHA-256 校验信息，无法自动更新。");
            best=release with {Bytes=size,Digest=digest?[7..]};
            current=Version.Parse(best.Version);
        }
        return best;
    }

    internal static async Task<FrameworkUpdate?> CheckAsync(HttpClient client,CancellationToken token)
    {
        using var time=CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(20));
        var state=Checks.GetOrCreateValue(client);
        if(DateTimeOffset.UtcNow<state.ApiAfter)
            return await CheckFeed(client,state,time.Token).ConfigureAwait(false);
        state.Status="";
        using var response=new MemoryStream();
        try
        {
            await Get(client,Api,response,4_194_304,null,time.Token).ConfigureAwait(false);
        }
        catch(ApiLimited rate)
        {
            state.ApiAfter=rate.RetryAt;
            return await CheckFeed(client,state,time.Token).ConfigureAwait(false);
        }
        response.Position=0;
        return SelectRelease(response);
    }

    static async Task<long> Get(HttpClient client,string url,Stream output,long limit,
                          IProgress<int>? progress,CancellationToken token,bool head=false)
    {
        Uri uri=new(url);
        for(int hops=0;;hops++)
        {
            using var request=new HttpRequestMessage(head?HttpMethod.Head:HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd("MMU/"+CurrentVersion);
            if(url==Api) request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token)
                .ConfigureAwait(false);
            if(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther)
            {
                Uri? target=response.Headers.Location;
                if(url==Api || url==Feed || hops>=3 || target is not { IsAbsoluteUri:true } || target.Scheme!="https" ||
                   !target.IsDefaultPort || target.UserInfo.Length!=0 ||
                   target.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"
                                          or "github-releases.githubusercontent.com"))
                    throw new InvalidDataException("MMU 下载重定向到了未经允许的地址。");
                uri=target;
                continue;
            }
            if(url==Api && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests &&
               (response.StatusCode==HttpStatusCode.TooManyRequests || response.Headers.RetryAfter!=null ||
                (response.Headers.TryGetValues("X-RateLimit-Remaining",out var remaining) && remaining.Contains("0"))))
                throw new ApiLimited(ResetTime(response));
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength>limit)
                throw new InvalidDataException("MMU 下载内容超过大小限制。");
            if(head) return response.Content.Headers.ContentLength??0;
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await CopyBounded(input,output,limit,progress,token).ConfigureAwait(false);
            return output.Length;
        }
    }

    static async Task CopyBounded(Stream input,Stream output,long limit,IProgress<int>? progress,CancellationToken token)
    {
        var buffer=new byte[81920];
        long received=0;
        int last=-1, count;
        while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
        {
            received+=count;
            if(received>limit) throw new InvalidDataException("MMU 更新内容超过大小限制。");
            await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            int percent=(int)(received*95/limit);
            if(percent!=last){ progress?.Report(percent); last=percent; }
        }
    }

    static async Task<string> ExpectedDigest(HttpClient client,FrameworkUpdate update,CancellationToken token)
    {
        if(update.Digest is string digest) return digest;
        using var hash=new MemoryStream();
        await Get(client,update.DownloadUrl+".sha256",hash,512,null,token).ConfigureAwait(false);
        string[] values=Encoding.ASCII.GetString(hash.ToArray()).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(values.Length is <1 or >2 || !Regex.IsMatch(values[0],@"\A[a-fA-F0-9]{64}\z") ||
           (values.Length==2 && values[1].TrimStart('*')!=update.FileName))
            throw new InvalidDataException("MMU 更新包的校验文件无效。");
        return values[0];
    }

    // Release.py packages these three files. Never extract a path provided by a ZIP.
    static async Task Extract(Stream input,string staged,CancellationToken token)
    {
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,leaveOpen:true);
        ZipArchiveEntry? exe=null;
        HashSet<string> seen=new();
        foreach(var e in zip.Entries)
        {
            if(!seen.Add(e.FullName) || e.FullName is not ("MMU/MMU.exe" or "MMU/LICENSE" or "MMU/使用说明.txt") ||
               e.Length>MaxSize || ((e.ExternalAttributes>>16)&0xf000)==0xa000)
                throw new InvalidDataException("MMU 更新包包含非预期的文件。");
            if(e.FullName=="MMU/MMU.exe") exe=e;
        }
        if(exe==null || exe.Length==0) throw new InvalidDataException("更新包中缺少 MMU.exe。");
        await using var source=exe.Open();
        await using var output=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await CopyBounded(source,output,exe.Length,null,token).ConfigureAwait(false);
        if(output.Length!=exe.Length) throw new InvalidDataException("MMU.exe 不完整。");
        output.Flush(true);
    }

    internal static async Task Download(HttpClient client,FrameworkUpdate update,string folder,
                                       IProgress<int>? progress,CancellationToken token)
    {
        if(!Canonical(update.Version) || Version.Parse(update.Version)<=Version.Parse(CurrentVersion) ||
           update.Bytes is <=0 or >MaxSize)
            throw new InvalidDataException("目标版本或更新包大小无效。");
        string expected=await ExpectedDigest(client,update,token).ConfigureAwait(false);
        await using var zip=new FileStream(Path.Combine(folder,"package.zip"),FileMode.CreateNew,FileAccess.ReadWrite,
            FileShare.None,81920,FileOptions.DeleteOnClose|FileOptions.Asynchronous);
        await Get(client,update.DownloadUrl,zip,update.Bytes,progress,token).ConfigureAwait(false);
        zip.Position=0;
        string hash=Convert.ToHexString(await SHA256.HashDataAsync(zip,token).ConfigureAwait(false));
        if(zip.Length!=update.Bytes || !hash.Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("MMU 更新包大小或 SHA-256 不符，已取消更新。");
        progress?.Report(96);
        zip.Position=0;
        string staged=Path.Combine(folder,ExeName);
        await Extract(zip,staged,token).ConfigureAwait(false);
        var info=FileVersionInfo.GetVersionInfo(staged);
        if(info.ProductName!="MMU" || info.ProductVersion!=update.Version)
            throw new InvalidDataException("更新包中的程序名称或版本不匹配。");
        progress?.Report(98);
    }
}
