using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Maybe;

internal static partial class SelfUpdate
{
    const string Feed=Repository+"/releases.atom";
    sealed class ApiLimited(DateTimeOffset retryAt):IOException
    {
        public DateTimeOffset RetryAt {get;}=retryAt;
    }
    sealed class CheckState
    {
        public DateTimeOffset ApiAfter;
        public string Status="";
    }
    static readonly ConditionalWeakTable<HttpClient,CheckState> Checks=new();
    internal static string SourceStatus=>Checks.GetOrCreateValue(GitHub).Status;

    static DateTimeOffset ResetTime(HttpResponseMessage response)
    {
        var now=DateTimeOffset.UtcNow;
        var retry=response.Headers.RetryAfter;
        DateTimeOffset? after=retry?.Date??(now+retry?.Delta);
        if(response.Headers.TryGetValues("X-RateLimit-Reset",out var values) &&
           long.TryParse(values.FirstOrDefault(),out long seconds) && seconds is >0 and <253402300799)
        {
            var until=DateTimeOffset.FromUnixTimeSeconds(seconds);
            if(!after.HasValue || until>after.Value) after=until;
        }
        return after>now ? after.Value : now.AddMinutes(1);
    }

    // A publisher-controlled release feed can confirm whether a newer tag
    // exists without retrying the REST request before the reset. Only exact
    // links into the same repository are accepted. No HTML is rendered.
    internal static FrameworkUpdate? SelectFeed(Stream stream)
    {
        XNamespace atom="http://www.w3.org/2005/Atom";
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4_194_304
        });
        var root=XDocument.Load(reader).Root;
        if(root?.Name!=atom+"feed") throw new InvalidDataException("无法读取 GitHub 发布订阅源。");
        var current=Version.Parse(CurrentVersion);
        FrameworkUpdate? result=null;
        bool matched=false;
        const string prefix=Repository+"/releases/tag/v";
        foreach(var entry in root.Elements(atom+"entry"))
        {
            var link=entry.Elements(atom+"link").Select(el=>(string?)el.Attribute("href"))
                .FirstOrDefault(h=>h!=null && h.StartsWith(prefix,StringComparison.Ordinal));
            if(link==null) continue;
            string version=link[prefix.Length..];
            if(!Canonical(version)) continue;
            matched=true;
            if(Version.Parse(version)<=current) continue;
            var content=entry.Element(atom+"content")?.Value??"";
            string notes=Regex.Replace(content,@"<[^>]{1,4096}>"," ",RegexOptions.None,TimeSpan.FromMilliseconds(300));
            // Atom does not indicate prerelease status. Treat it conservatively.
            result=new(version,true,entry.Element(atom+"title")?.Value??"v"+version,
                WebUtility.HtmlDecode(notes).Trim(),0,null){FromFeed=true};
            current=Version.Parse(version);
        }
        if(!matched) throw new InvalidDataException("订阅源中没有可确认的 MMU 版本。");
        return result;
    }

    static async Task<FrameworkUpdate?> CheckFeed(HttpClient client,CheckState state,CancellationToken token)
    {
        string limit=$"GitHub API 已限流，预计 {state.ApiAfter.ToLocalTime():MM-dd HH:mm:ss} 恢复。";
        state.Status=limit+"订阅源也未能完成检查，请稍后重试。";
        using var feed=new MemoryStream();
        await Get(client,Feed,feed,4_194_304,null,token).ConfigureAwait(false);
        feed.Position=0;
        var release=SelectFeed(feed);
        if(release!=null)
        {
            // Never trust feed-supplied download links or skip either check.
            // The regular download path still checks the digest and binary.
            state.Status=limit+"发现更高版本，但无法验证附件和校验文件。";
            var digest=await ExpectedDigest(client,release,token).ConfigureAwait(false);
            long size=await Get(client,release.DownloadUrl,Stream.Null,MaxSize,null,token,head:true).ConfigureAwait(false);
            if(size<=0) throw new InvalidDataException("无法确认安装包大小。");
            release=release with {Bytes=size,Digest=digest};
        }
        state.Status=limit+"已通过 GitHub 发布订阅源核对版本。";
        return release;
    }
}
