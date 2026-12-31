namespace ProtocolRank;

// All crops come from the same 1280x720 MaaCore preparation frame. Never
// retain MaaCore's rented buffer. No model training or disk I/O in a game.
internal sealed partial class MaaPlayer
{
    internal sealed record Spot(int Key,int Score,int Badge,int Arrow,int Delta,byte[] Print);
    internal sealed record ScanResult(Spot[] Cells,int Count,bool Reliable,int Gap)
    {
        internal IEnumerable<Spot> Occupants=>Cells.Take(Count);
        internal bool Has(int key)=>Occupants.Any(c=>c.Key==key);
        internal int Mask=>Occupants.Aggregate(0,(mask,c)=>mask|(1<<c.Key));
    }
    static int Address(Place a)=>a.Y*7+a.X;
    static Place AtKey(int k,string dir="right")=>new(k%7,k/7,dir);

    internal sealed class GridScanner
    {
        readonly Dictionary<int,byte[]> background=[];
        internal bool Ready=>background.Count>0;
        internal void Clear()=>background.Clear();
        internal void CaptureEmpty(byte[] bgr,int[][] tiles,int offset)
        {
            background.Clear();
            foreach(var t in tiles)
                background[7*t[1]+t[0]]=Sample(bgr,new(t[0],t[1],""),offset);
        }
        internal bool EmptyAt(byte[] frame,int key,int offset)=>
            background.TryGetValue(key,out var blank) && Difference(Sample(frame,AtKey(key),offset),blank)<=18;
        // Store mean BGR for each 3x3 block of a sprite, including its
        // outline. A 12x18 thumbnail is independent of the board camera.
        static byte[] Describe(byte[] crop)
        {
            byte[] color=new byte[12*18*3];
            for(int y=0;y<18;y++)
            for(int x=0;x<12;x++)
            for(int c=0;c<3;c++)
            {
                int sum=0;
                for(int j=0;j<3;j++)
                {
                    int p=(y*3+j)*108+x*9+c;
                    sum+=crop[p]+crop[p+3]+crop[p+6];
                }
                color[(y*12+x)*3+c]=(byte)(sum/9);
            }
            return color;
        }
        internal ScanResult Measure(byte[] bgr,int offset,int expected)
        {
            List<Spot> scores=[];
            foreach(var (key,blank) in background)
            {
                var at=AtKey(key);
                var sample=Sample(bgr,at,offset);
                int edge=0;
                for(int p=108;p<sample.Length;p+=3)
                    if(Math.Abs(sample[p]-sample[p-108])>48 ||
                       Math.Abs(sample[p+1]-sample[p-107])>48 ||
                       Math.Abs(sample[p+2]-sample[p-106])>48)edge++;
                int diff=Difference(sample,blank);
                int badge=BoardBadge(bgr,at.X,at.Y,offset);
                int arrow=Arrow(bgr,at.X,at.Y,offset);
                int value=10*diff+Math.Min(200,badge)*13/20+Math.Min(98,arrow)*2/5+edge/5;
                // Outside the HUD-covered row, a large background change with
                // neither tier nor facing evidence is often the adjacent sprite
                // extending across the tile. Keep it as a weaker candidate.
                if(at.Y!=0 && arrow<45 && (badge<110 || badge<145 && diff<48))value=value*3/5;
                // A partially visible neighbouring sprite often changes only
                // one end of this crop. A real operator usually spans both.
                if(diff>=20 && badge<145)
                {
                    int upper=0,lower=0;
                    for(int p=0;p<1944;p++)
                    {
                        upper+=Math.Abs(sample[p]-blank[p]);
                        lower+=Math.Abs(sample[p+3888]-blank[p+3888]);
                    }
                    if(Math.Min(upper,lower)<16*1944)value=value*2/3;
                }
                scores.Add(new(key,value,badge,arrow,diff,Describe(sample)));
            }
            var rows=scores.OrderByDescending(c=>c.Score).ToArray();
            // The HUD constrains the count, but cannot force an empty or
            // occluded cell to be classified as a piece.
            int count=Math.Clamp(expected,0,rows.Length);
            // A sale can remove the sprite while Slots still shows the old
            // number. Require a wide separation and a nearly blank extra tile.
            // The caller still requires a receipt before changing the roster.
            bool recovered=false;
            if(expected<0 || expected>9 || expected==0 && rows.Length>0 && rows[0].Score>=700)
            {
                // Reject a gross HUD outlier unless there is a single clean
                // visual split. The player separately checks the receipt.
                int split=rows.Count(c=>c.Score>=480);
                if(split is >0 and <=9 && (split==rows.Length || rows[split].Score<340 ||
                    rows[split].Score<460 && rows[split-1].Score-rows[split].Score>=100))
                {
                    count=split;recovered=true;
                }
            }
            if(!recovered && expected==count && count>0 && rows[count-1].Score<380 &&
                (count==1 || rows[count-2].Score>=510))count--;
            int low=count==0?1000:rows[count-1].Score;
            int high=count==rows.Length?0:rows[count].Score;
            bool valid=Ready && (recovered || expected>=0 && expected<=rows.Length) && low>=380 && high<=660 && low-high>=50 &&
                rows.Take(count).All(c=>c.Delta>=21);
            return new(rows,count,valid,low-high);
        }
    }

    internal sealed class PortraitBank
    {
        // Per-instance samples preserve duplicate operators and different
        // promotions. Only confirmed pieces can be examples, never guesses.
        sealed record Portrait(int Id,string Name,string Dir,bool Elite,byte[] Print,bool Verified);
        readonly List<Portrait> memory=[];
        // A sold UID must never compete in assignment. Keep a bounded
        // reference only for independent confirmation of a future title.
        readonly Dictionary<string,List<byte[]>> archive=[];
        internal int Count=>memory.Count;
        internal void Clear(){memory.Clear();archive.Clear();}
        internal void Drop(int id)
        {
            foreach(var p in memory.Where(p=>p.Id==id && p.Verified))
            {
                if(!archive.TryGetValue(p.Name,out var saved))archive[p.Name]=saved=[];
                if(saved.Count==3)saved.RemoveAt(0);
                saved.Add(p.Print);
            }
            memory.RemoveAll(p=>p.Id==id);
        }
        internal void Learn(int id,string name,string dir,bool elite,byte[] pixels,bool verified=false)
        {
            if(memory.Any(p=>p.Id==id && p.Name==name && p.Elite==elite && p.Dir==dir && (!verified || p.Verified) && Distance(p.Print,pixels)<7))return;
            if(memory.Count(p=>p.Id==id)>=6)memory.RemoveAt(memory.FindIndex(p=>p.Id==id));
            memory.Add(new(id,name,dir,elite,pixels,verified));
        }
        // Center crop, with a one-block registration search for idle motion.
        internal static int Distance(byte[] a,byte[] b)
        {
            int best=int.MaxValue;
            for(int y=-1;y<=1;y++)
            for(int x=-1;x<=1;x++)
            {
                int sum=0;
                for(int j=2;j<16;j++)
                for(int i=2;i<10;i++)
                {
                    int p=(j*12+i)*3,q=p+(y*12+x)*3;
                    sum+=Math.Abs(a[p]-b[q])+Math.Abs(a[p+1]-b[q+1])+Math.Abs(a[p+2]-b[q+2]);
                }
                best=Math.Min(best,sum/(14*8*3));
            }
            return best;
        }
        internal int Cost(int id,byte[] pixels)=>memory.Where(p=>p.Id==id)
            .Select(p=>Distance(p.Print,pixels)).DefaultIfEmpty(-1).Min();
        internal (int Id,string Dir,int Cost)? Match(byte[] pixels)
        {
            var found=memory.Select(p=>(p.Id,p.Dir,Cost:Distance(p.Print,pixels)))
                .OrderBy(p=>p.Cost).DistinctBy(p=>p.Id).Take(2).ToArray();
            if(found.Length==0 || found[0].Cost>17 ||
               found.Length>1 && found[1].Cost-found[0].Cost<9)return null;
            return found[0];
        }
        internal bool Supports(string name,byte[] print)=>
            memory.Any(p=>p.Verified && p.Name==name && Distance(p.Print,print)<=15) ||
            archive.TryGetValue(name,out var samples) && samples.Any(p=>Distance(p,print)<=15);
    }
}
