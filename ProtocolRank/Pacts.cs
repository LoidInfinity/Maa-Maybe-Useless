using System.Numerics;
using System.Text.Json;

namespace ProtocolRank;

internal static class Pacts
{
    // The labels are very dim and often missed by text detection. Compare only glyphs,
    // ignoring the tint of the selected group and the separate "incomplete roster" badge.
    static readonly Dictionary<string,byte[]> Labels = JsonSerializer.Deserialize<Dictionary<string,byte[]>>(
        typeof(Pacts).Assembly.GetManifestResourceStream("Pacts.json")!)!;

    static string? Match(byte[] image,int cx,int cy)
    {
        string? name=null;
        double best=.68;
        Span<byte> sample=stackalloc byte[(86*22+7)/8];
        for(int y=cy-3;y<=cy+3;y++)
        for(int x=cx-4;x<=cx+4;x++)
        {
            sample.Clear();
            int count=0, i=0;
            for(int r=y-11;r<y+11;r++)
            for(int c=x-43;c<x+43;c++,i++)
            {
                if(image[(r*1280+c)*3+2]<78) continue;
                sample[i>>3]|=(byte)(1<<(i&7));
                count++;
            }
            if(count<40 || count>600) continue;
            foreach(var (key,mask) in Labels)
            {
                int common=0,total=count;
                for(int j=0;j<sample.Length;j++)
                {
                    common+=BitOperations.PopCount((uint)(sample[j]&mask[j]));
                    total+=BitOperations.PopCount(mask[j]);
                }
                double score=2.0*common/total;
                if(score>best) {best=score;name=key;}
            }
        }
        return name;
    }

    // Only the chosen column gets a solid green underline. A detected
    // Ready button alone does not prove that the last tap switched sides.
    internal static bool? SelectedRight(byte[] frame)
    {
        if (frame.Length<1280*720*3) return null;
        bool Highlight(int left)
        {
            int marked=0;
            for (int y=466;y<=470;y++)
            for (int x=left;x<left+360;x++)
            {
                int p=(y*1280+x)*3;
                if(frame[p]>110 && frame[p+1]>155 && frame[p+2]<55) marked++;
            }
            return marked>1300;
        }
        bool l=Highlight(47),r=Highlight(490);
        return l==r ? null : r;
    }

    internal static void Read(byte[] frame,Action<string,string> record)
    {
        (int x,int y)[] points=[(134,315),(233,315),(333,315),(185,448),(283,448),
                                (564,315),(664,315),(763,315),(614,448),(715,448)];
        for(int i=0;i<points.Length;i++)
        {
            var (x,y)=points[i];
            if(Match(frame,x,y) is string name) record("Pact"+i,name);
        }
    }
}
