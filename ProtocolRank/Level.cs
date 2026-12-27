using System.Text.Json;

namespace ProtocolRank;

internal static class Levels
{
    // Two separate digit masks from the level picker at MAA's normalized resolution.
    static readonly byte[][][] Masks = JsonSerializer.Deserialize<byte[][][]>(
        typeof(Levels).Assembly.GetManifestResourceStream("Levels.json")!)!;

    internal static int Read(byte[] image)
    {
        if (image.Length < 1280*720*3) return 0;
        int Red(int x,int y) => image[3*(y*1280+x)+2];
        int peak=0;
        for(int y=310;y<352;y++)
            for(int x=1167;x<1235;x++) peak=Math.Max(peak,Red(x,y));
        if(peak<191) return 0;
        var detail=Match(0,1175,312,52,38,8,2,(peak*89+99)/100,155,64);
        if(detail==0) return 0;
        int footer=Match(1,100,680,25,19,1,1,145,51,12);
        return detail==footer ? detail : 0;

        int Match(int field,int x,int y,int w,int h,int dx,int dy,int threshold,int limit,int gap)
        {
            var scores=Enumerable.Repeat(int.MaxValue,20).ToArray();
            Span<byte> pixels=stackalloc byte[(w*h+7)/8];
            for(int row=y-dy;row<=y+dy;row++)
            for(int col=x-dx;col<=x+dx;col++)
            {
                pixels.Clear();
                int i=0;
                for(int r=row;r<row+h;r++)
                for(int c=col;c<col+w;c++,i++)
                    if(Red(c,r)>=threshold) pixels[i>>3]|=(byte)(1<<(i&7));
                for(int n=0;n<scores.Length;n++)
                {
                    int distance=0;
                    var pattern=Masks[n][field];
                    for(int j=0;j<pixels.Length;j++)
                        distance+=System.Numerics.BitOperations.PopCount((uint)(pixels[j]^pattern[j]));
                    scores[n]=Math.Min(scores[n],distance);
                }
            }
            int best=Array.IndexOf(scores,scores.Min());
            return scores[best]<=limit && scores.Count(s=>s<scores[best]+gap)==1 ? best+1 : 0;
        }
    }
}

internal enum Decision { Seek, Begin, Finished, Stop }

internal sealed class Summit
{
    int previous,swipes,readErrors;
    internal int Selected { get; private set; }

    // An unlocked level can jump several steps. Never infer it from win count.
    public Decision Observe(int level)
    {
        if(++swipes>12 || level is <0 or >20) return Decision.Stop;
        if(level==0)
        {
            previous=0;
            return ++readErrors<=2 ? Decision.Seek : Decision.Stop;
        }
        if(level<Selected) return Decision.Stop;
        Selected=level;
        if(level!=previous)
        {
            previous=level;
            return Decision.Seek;
        }
        return level==20 ? Decision.Finished : Decision.Begin;
    }
}
