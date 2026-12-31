using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ProtocolRank;

// A small ABI adapter lets this plugin call the MAA distribution's own
// recognizer on a single screen. Unknown MAA dependencies use OcrDetect.
internal sealed class ShopReader : IDisposable
{
    const string OcrHash="17EA0EC37451A88B976969F0065399F97D3C68F1EDFD8ADF5C77173CFDC6BFF3";
    const string CvHash="B9709EFD394D8FDD656AFD98A7B71EF4CCF7204DEEED30B66EAAD671408FC79D";
    const int Stride=128;
    readonly object gate=new();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint Open([MarshalAs(UnmanagedType.LPUTF8Str)] string model,[MarshalAs(UnmanagedType.LPUTF8Str)] string keys);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Batch(nint ctx,byte[] image,int size,int[] rectangles,int count,[Out] byte[] words,int bytes,[Out] float[] scores);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Close(nint ctx);
    nint library,ctx;
    Batch? read;
    Close? close;
    static readonly (string Key,int[] Rect)[] Fields=BuildFields();
    static readonly int[] Rectangles=Fields.SelectMany(f=>f.Rect).ToArray();
    static readonly int[] Lines=(from x in new[]{181,524,866} from y in new[]{336,357,381,405}
                                  from v in new[]{x,y,276,25} select v).ToArray();
    static readonly int[] Picker=[976,309,261,44,15,676,119,28];
    static readonly int[] Labels=new (int x,int y)[]{(134,315),(233,315),(333,315),(185,448),(283,448),
        (564,315),(664,315),(763,315),(614,448),(715,448)}.SelectMany(p=>new[]{p.x-44,p.y-13,88,26}).ToArray();
    static (string Key,int[] Rect)[] BuildFields()
    {
        var cells=new List<(string,int[])>{
            ("Round",[479,20,35,26]),("Gold",[1187,515,26,26]),("Slots",[1248,377,29,28]),
            ("Life",[789,20,57,26]),("Roll",[1180,420,31,26])
        };
        for(int i=0;i<3;i++)
        {
            int x=63+162*i;
            cells.Add(("Label"+i,[x-36,561,72,25]));
            cells.Add(("Lv"+i,[x-44,582,88,48]));
            cells.Add(("Up"+i,[x-17,519,34,28]));
        }
        for(int i=0;i<6;i++)
        {
            int x=203+162*i;
            cells.Add(("Name"+i,[x-50,671,127,26]));
            cells.Add(("Cost"+i,[x-11,523,22,20]));
        }
        cells.Add(("FreeRoll",[1154,414,81,35]));
        cells.Add(("ZeroSlots",[1256,378,23,28]));
        cells.Add(("LockText",[1004,440,97,42]));
        cells.Add(("FullText",[475,482,330,35]));
        return cells.ToArray();
    }
    public bool Active=>ctx!=0;
    static bool Matches(string file,string digest)
    {
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream))==digest;
    }
    public static ShopReader? Create(string host,string module,Action<string> log)
    {
        var reader=new ShopReader();
        try
        {
            if(!Matches(Path.Combine(host,"fastdeploy_ppocr_maa.dll"),OcrHash) ||
               !Matches(Path.Combine(host,"opencv_world4_maa.dll"),CvHash))
                throw new InvalidDataException("MAA 识别库版本不同");
            string folder=Path.Combine(host,"resource","PaddleOCR","rec");
            reader.library=NativeLibrary.Load(Path.GetFullPath(module));
            T Fn<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(reader.library,name));
            reader.read=Fn<Batch>("ReadShop");
            reader.close=Fn<Close>("CloseReader");
            reader.ctx=Fn<Open>("OpenReader")(Path.Combine(folder,"inference.onnx"),Path.Combine(folder,"keys.txt"));
            if(!reader.Active)throw new InvalidDataException("MAA OCR 初始化失败");
            log("已启用 MAA 原生商店批量识别。");
            return reader;
        }
        catch(Exception ex)
        {
            reader.Dispose();
            log("改用 MaaCore 逐项识别。"+ex.Message);
            return null;
        }
    }
    (string Text,float Score)[]? Recognize(byte[] frame,int[] rectangles)
    {
        lock(gate)
        {
            if(!Active || frame.Length<1280*720*3)return null;
            int count=rectangles.Length/4;
            var output=new byte[Stride*count];
            var confidence=new float[count];
            if(read!(ctx,frame,frame.Length,rectangles,count,output,output.Length,confidence)!=1)return null;
            var results=new (string,float)[count];
            for(int i=0;i<count;i++)
            {
                var b=output.AsSpan(i*Stride,Stride);
                int end=b.IndexOf((byte)0);
                results[i]=(end<1?"":Encoding.UTF8.GetString(b[..end]).Trim(),confidence[i]);
            }
            return results;
        }
    }
    // Re-read two full name lines using the host recognizer. Restrict the
    // fallback to exact names agreed upon by two independent crops.
    internal JObject? Detail(byte[] frame,IEnumerable<string> names)
    {
        var lines=Recognize(frame,[14,181,168,31,12,179,193,34,14,182,127,28]);
        if(lines==null)return null;
        var hits=lines.Where(s=>s.Score>=.96 && names.Contains(s.Text))
            .GroupBy(s=>s.Text).Where(g=>g.Count()>=2).ToArray();
        if(hits.Length!=1 || lines.Any(s=>s.Score>=.96 && names.Contains(s.Text) && s.Text!=hits[0].Key))return null;
        return new JObject {["text"]=hits[0].Key,["score"]=hits[0].Min(s=>s.Score),["via"]="maa-detail"};
    }
    int cardShift;
    internal bool ShopMoving=>cardShift!=0;
    internal string[] CardLines(byte[] frame,int column)
    {
        int x=203+162*column+cardShift;
        var a=Recognize(frame,[x-51,670,123,28,x-50,672,113,24,x-52,669,129,29]);
        var lines=a?.Where(s=>s.Score>=.60).Select(s=>s.Text).ToList()??[];
        if(lines.All(t=>t.Length<=1))
        {
            // Narrower lines still span three Chinese glyphs. Do not promote
            // a clipped prefix of a longer name into a single-character card.
            var narrow=Recognize(frame,[x-49,670,65,27,x-49,670,80,27]);
            if(narrow is {Length:2} && narrow.All(t=>t.Score>=.72 && t.Text.Length==1) &&
               narrow[0].Text==narrow[1].Text)lines.AddRange(narrow.Select(t=>t.Text));
        }
        // A one-character name often disappears in the full-width card ROI.
        // Do not accept a prefix when the rest of the line contains white ink.
        if(lines.All(t=>t.Length<=1))
        {
            int ink=0;
            for(int y=675;y<=692;y++)
            for(int u=x-25;u<x+63;u++){
                int j=3*(1280*y+u);
                if(frame[j]>170 && frame[j+1]>178 && frame[j+2]>164)ink++;
            }
            if(ink<10){
                var glyphs=Recognize(frame,ShopMoving ?
                    [x-48,671,25,26,x-48,671,29,26,x-53,671,26,26,x-54,671,31,26] :
                    [x-48,671,25,26,x-48,671,29,26,x-51,669,25,26,x-51,669,29,26]);
                if(glyphs!=null)
                    foreach(var g in glyphs.Where(s=>s.Score>=.78 && s.Text.Length==1).GroupBy(s=>s.Text))
                        if(g.Count()>=2)lines.AddRange([g.Key,g.Key]);
            }
        }
        return lines.ToArray();
    }
    internal IEnumerable<string> FrozenLines(byte[] frame,int column)
    {
        // The blue frost overlay obscures the lower half of the shop text.
        int x=153+162*column+cardShift;
        var words=Recognize(frame,[x,673,77,22,x,673,85,22,x,671,85,26,x,671,110,26]);
        return words?.Where(t=>t.Score>=.80 && t.Text.Length>=3).Select(t=>t.Text)??[];
    }
    public string[]? Descriptions(byte[] frame)=>Recognize(frame,Lines)?.Chunk(4)
        .Select(group=>string.Concat(group.Where(line=>line.Score>=.76).Select(line=>line.Text))).ToArray();
    internal Dictionary<string,int> Layers(byte[] frame,HashSet<string> known)
        =>ReadBar(frame,known).Active;
    // Check only the two small glyphs the native OCR often drops or reads as 8/6.
    static int? NarrowCounter(byte[] frame,int x)
    {
        bool Ink(int dx,int y)=>frame[(1280*y+x+dx)*3+2]>171;
        for(int y=102;y<=112;y++)
        for(int d=6;d<=15;d++)if(Ink(-d,y)||Ink(d,y))return null;
        int both=0,spine=0,middle=0;
        for(int y=104;y<=110;y++)
        {
            if((Ink(-5,y)||Ink(-4,y)) && (Ink(4,y)||Ink(3,y)))both++;
            if(Ink(0,y))spine++;
            if(y is >=105 and <=109 && (Ink(0,y)||Ink(-1,y)||Ink(1,y)))middle++;
        }
        if(both>=6 && middle==0 && Ink(0,102) && Ink(0,112))return 0;
        if(spine==7 && both==0 && Ink(-2,104) && Ink(0,112) &&
            !Enumerable.Range(106,7).Any(y=>Ink(-3,y)||Ink(3,y)))return 1;
        return null;
    }
    internal sealed record LayerBar(Dictionary<string,int> Active,int Lit,int Missing);
    internal LayerBar ReadBar(byte[] frame,HashSet<string> known)
    {
        var active=new Dictionary<string,int>();
        int lit=0,missing=0;
        if(frame.Length<1280*720*3)return new(active,0,0);
        // Short bars are centred. At eight icons the whole bar moves left
        // by 20 px and becomes scrollable. Anchor each crop to its own ring.
        var boxes=new List<int>();
        for(int x=320;x<=960;x+=20)
        {
            int rim=0,left=0,right=0;
            for(int y=82;y<=92;y++)
            {
                int i=3*(1280*y+x)+1;
                rim+=frame[i-75];left+=frame[i-90];right+=frame[i+90];
            }
            if(rim<1950 || rim-left<800 || left>1230 || right>1230)continue;
            // A lit progress ring alone does not mean the covenant is active.
            int fill=0;
            for(int y=70;y<100;y+=2)
            for(int u=x-18;u<x+18;u+=2)
            {
                int p=(1280*y+u)*3;
                if(frame[p+1]>138 && frame[p+1]-frame[p+2]>65)fill++;
            }
            if(fill<120)continue;
            lit++;
            boxes.AddRange([x-36,114,72,22,x-18,96,36,21]);
        }
        if(boxes.Count==0)return new(active,0,0);
        var words=Recognize(frame,boxes.ToArray());
        if(words==null)return new(active,lit,lit);
        for(int i=0;i<words.Length;i+=2)
        {
            var (name,confidence)=words[i];
            var (num,score)=words[i+1];
            if(!known.Contains(name) || confidence<.80){missing++;continue;}
            if(name is "绝技" or "独行" or "协防干员")continue;
            if(NarrowCounter(frame,boxes[i*4]+36) is int small)
            {
                active[name]=small;continue;
            }
            if(score<.78 || !int.TryParse(num,out int n) || n is <0 or >999)
            {
                missing++;
                continue;
            }
            active[name]=n;
        }
        return new(active,lit,missing);
    }
    public string[]? Pacts(byte[] frame)=>Recognize(frame,Labels)?.Select(word=>word.Score>=.82?word.Text:"").ToArray();
    public int? Level(byte[] frame)
    {
        var words=Recognize(frame,Picker);
        if(words==null)return null;
        static int Read((string Text,float Score) word)
        {
            if(word.Score<.82)return 0;
            string text=word.Text.TrimStart('中').TrimEnd('×');
            return text.StartsWith("规程等级",StringComparison.Ordinal) &&
                int.TryParse(text[4..],out int n) && n is >=1 and <=20?n:0;
        }
        int level=Read(words[0]);
        return level==Read(words[1])?level:0;
    }
    // After the unit lands the scene recentres on the facing diamond. Its
    // upper-left red cancel corner is visible even with the shop covered.
    internal bool DirectionPrompt(byte[] frame)
    {
        if(frame.Length<1280*720*3)return false;
        int red=0;
        for(int y=141;y<169;y+=2)
        for(int x=470;x<532;x+=2)
        {
            int i=(1280*y+x)*3;
            if(frame[i+2]>115 && frame[i+2]-Math.Max(frame[i],frame[i+1])>60)red++;
        }
        if(red<100)return false;
        var word=Recognize(frame,[468,170,64,22]);
        return word is {Length:1} && word[0].Score>=.90 && word[0].Text=="点击取消";
    }
    // Independent of preview classification. Reference signatures are median
    // BGR cell means from previous empty boards, without the shop or header.
    static readonly Lazy<Dictionary<string,int[]>> Grids=new(()=>
    {
        using var file=typeof(ShopReader).Assembly.GetManifestResourceStream("EmptyGrids.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,int[]>>(file)!;
    });
    internal static string EmptyMap(byte[] frame)
    {
        if(frame.Length<1280*720*3)return "";
        int[] signature=new int[4*16*3];
        for(int y=128;y<384;y++)
        for(int x=128;x<1152;x++)
        {
            int idx=3*((y-128)/64*16+(x-128)/64),p=3*(1280*y+x);
            for(int ch=0;ch<3;ch++)signature[idx+ch]+=frame[p+ch];
        }
        var maps=Grids.Value.Select(entry=>(Id:entry.Key,
            Error:entry.Value.Select((n,i)=>Math.Abs(n-signature[i]/4096)).Average()))
            .OrderBy(t=>t.Error).Take(2).ToArray();
        return maps.Length==2 && maps[0].Error<4 && maps[1].Error-maps[0].Error>4 ? maps[0].Id : "";
    }
    public bool Scan(byte[] frame,Action<string,JObject> emit)
    {
        if(frame.Length<1280*720*3)return false;
        // The hidden round shifts the life counter. Cropping the green
        // tower together with a single 8 can result in a spurious 18.
        cardShift=0;
        var boxes=(int[])Rectangles.Clone();
        int hp=Array.FindIndex(Fields,f=>f.Key=="Life")*4;
        for(int x=833;x>=760;x--)
        {
            int tint=0;
            for(int y=23;y<43;y++)
            {
                int i=(1280*y+x)*3;
                int b=frame[i],g=frame[i+1],r=frame[i+2];
                if(g>95 && b>76 && g-r>=75 && g+40>b)tint++;
            }
            if(tint<6)continue;
            boxes[hp]=x+2;boxes[hp+1]=21;boxes[hp+2]=32;boxes[hp+3]=25;
            break;
        }
        var words=Recognize(frame,boxes);
        if(words==null)return false;
        int panel=-1;
        for(int i=0;i<3;i++)
        {
            var label=words[5+3*i];
            if(!label.Text.Equals("LEVEL",StringComparison.OrdinalIgnoreCase) || label.Score<.85)continue;
            if(panel!=-1)return false;
            panel=i;
        }
        if(panel==-1)
        {
            // During expansion the LEVEL panel can lag the cards horizontally.
            // Keep the numeral if legible, but read the price at the label's
            // actual centre so the trailing zero of a two-digit price is visible.
            var offsets=new[]{0,18,-18};
            var areas=new List<int>();
            for(int i=0;i<3;i++)
            foreach(int dx in offsets)
            {
                int x=63+162*i+dx;
                areas.AddRange([x-40,560,80,26,x-36,562,72,26]);
            }
            var retry=Recognize(frame,areas.ToArray());
            if(retry==null)return false;
            var found=retry.Chunk(2).Select((group,k)=>(group,k))
                .Where(p=>p.group.All(t=>t.Score>=.92 && t.Text.Equals("LEVEL",StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(p=>p.group.Min(t=>t.Score)).ToArray();
            if(found.Length==0 || found.Select(p=>p.k/3).Distinct().Count()!=1)return false;
            panel=found[0].k/3;
            int cx=63+162*panel+offsets[found[0].k%3];
            var verify=Recognize(frame,[cx-17,519,34,28,cx-15,520,30,26,
               cx-13,521,26,24,cx-14,520,28,26,cx-44,582,88,48]);
            if(verify==null)return false;
            var costs=verify.Take(4).Where(t=>t.Score>=.80 && int.TryParse(t.Text,out int amount) && amount is >=0 and <=20)
                .GroupBy(t=>t.Text).OrderByDescending(g=>g.Count()).ToArray();
            if(costs.Length==0 || costs[0].Count()<2 || costs.Skip(1).Any(g=>g.Count()>=2))return false;
            words[5+3*panel]=found[0].group[0];
            words[7+3*panel]=costs[0].MaxBy(t=>t.Score);
            if(words[6+3*panel].Score<.56)words[6+3*panel]=verify[4];
            cardShift=offsets[found[0].k%3];
            if(cardShift!=0)
            {
                int first=Array.FindIndex(Fields,t=>t.Key=="Name0");
                var line=boxes[(first*4)..((first+12)*4)];
                for(int i=0;i<line.Length;i+=4)line[i]+=cardShift;
                if(Recognize(frame,line) is {} shifted)
                    Array.Copy(shifted,0,words,first,shifted.Length);
            }
        }
        // Re-read ambiguous resource digits against adjacent native OCR crops.
        // In particular a single 0 or 1 may occupy only the right half of its box.
        void RecoverNumber(int index,int max,params int[] areas)
        {
            if(words[index].Score>=.70 && int.TryParse(words[index].Text,out int v) && v>=0 && v<=max)return;
            var retry=Recognize(frame,areas);
            if(retry==null)return;
            var matches=retry.Where(t=>t.Score>=.79 && int.TryParse(t.Text,out int n) && n>=0 && n<=max)
                .GroupBy(t=>t.Text).Where(g=>g.Count()>=2).ToArray();
            if(matches.Length==1)words[index]=matches[0].OrderByDescending(t=>t.Score).First();
        }
        RecoverNumber(1,99,1185,514,31,29,1188,517,24,23,1184,516,34,25);
        RecoverNumber(2,12,1254,377,25,27,1255,379,24,25,1251,376,28,30);
        // The narrow right-aligned box clips the left stroke of a zero
        // against a bright map. Centre the digit and require a second vote.
        static bool IsZero(string s)=>s is "0" or "o" or "O" or "０";
        if(words[2].Score<.50 && IsZero(words[2].Text))
        {
            var alternate=Recognize(frame,[1244,379,32,22,1244,378,32,24,1251,380,18,20,
                                           1250,380,20,20,1250,379,20,22,1248,380,24,20]);
            if(alternate!=null && alternate.Count(t=>IsZero(t.Text) && t.Score>=.55)>=3 &&
               (alternate.Count(t=>IsZero(t.Text) && t.Score>=.70)>=2 ||
                alternate.Length==6 && alternate.All(t=>IsZero(t.Text) && t.Score>=.55)) &&
               !alternate.Any(t=>t.Score>=.70 && !IsZero(t.Text)))
                words[2]=("0",alternate.Where(t=>IsZero(t.Text)).Max(t=>t.Score));
            // On a dark but busy background all eight native OCR crops may
            // agree with low confidence. Keep the confidence intact. Confirm
            // the hollow shape separately, excluding 6/8/9 and a partial arc.
            else if(alternate is {Length:6} && alternate.All(t=>IsZero(t.Text)) &&
                    IsZero(words[Array.FindIndex(Fields,f=>f.Key=="ZeroSlots")].Text))
            {
                bool Ink(int x,int y)
                {
                    int j=(y*1280+x)*3;
                    return Math.Min(frame[j],Math.Min(frame[j+1],frame[j+2]))>=142;
                }
                bool Row(int y)=>Enumerable.Range(1257,6).Count(x=>Ink(x,y))>=3;
                bool Side(int x,int y)=>Ink(x,y)||Ink(x+1,y)||Ink(x+2,y);
                for(int y0=382;y0<=401;y0++)
                {
                    if(!Row(y0) || !(Row(y0+10)||Row(y0+11)||Row(y0+12)))continue;
                    if(!Enumerable.Range(y0+3,6).All(y=>Side(1254,y)&&Side(1263,y)&&
                        !Ink(1259,y)&&!Ink(1260,y)))continue;
                    emit("ZeroOutline",new JObject {["text"]="0",["via"]="eight-crops-and-ring"});
                    break;
                }
            }
        }
        // The deployment counter moves down briefly as the FREE banner
        // slides in. Anchor the retry on the glyph, not the shop buttons.
        if(words[2].Score<.50)
        {
            int top=0;
            for(int y=382;y<=410 && top==0;y++)
            {
                int lit=0;
                for(int x=1254;x<=1265;x++)
                {
                    int j=3*(y*1280+x);
                    if(Math.Min(frame[j],Math.Min(frame[j+1],frame[j+2]))>=153)lit++;
                }
                if(lit>=3)top=y;
            }
            if(top>=391)
            {
                var shift=Recognize(frame,[1248,top-6,29,28,1244,top-6,32,24,1250,top-4,20,22,1248,top-3,24,20]);
                if(shift!=null)
                {
                    var votes=shift.Where(t=>t.Score>=.55)
                        .Select(t=>(Text:IsZero(t.Text)?"0":t.Text,t.Score)).ToArray();
                    if(votes.Length>=3 && votes.Count(v=>v.Score>=.70)>=2 && votes.All(v=>v.Text==votes[0].Text) &&
                       int.TryParse(votes[0].Text,out int value) && value is >=0 and <=12)
                        words[2]=votes.MaxBy(t=>t.Score);
                }
            }
        }
        int costIndex=7+panel*3;
        var cost=words[costIndex];
        if(cost.Score<.76 || !int.TryParse(cost.Text,out _)){
            int center=63+162*panel;
            var narrow=Recognize(frame,[center-14,519,26,26,center-12,521,26,26]);
            if(narrow is {Length:2} && narrow[0].Text==narrow[1].Text &&
               narrow.All(w=>w.Score>=.90) && int.TryParse(narrow[0].Text,out int n) && n is >0 and <=20)
                words[costIndex]=narrow[0];
        }
        for(int i=0;i<Fields.Length;i++)
        {
            if(i>=5 && i<14 && (i-5)/3!=panel)continue;
            var (text,score)=words[i];
            if(text.Length!=0)emit(Fields[i].Key,new JObject{["text"]=text,["score"]=score});
        }
        return true;
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(ctx!=0){close!(ctx);ctx=0;}
            if(library!=0){NativeLibrary.Free(library);library=0;}
        }
    }
}
