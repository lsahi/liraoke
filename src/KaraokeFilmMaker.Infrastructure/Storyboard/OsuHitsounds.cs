using System.Globalization;
using System.Runtime.InteropServices;
using KaraokeFilmMaker.Domain.Projects;
using KaraokeFilmMaker.Infrastructure.Media;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

internal static class OsuHitsounds
{
    internal sealed record Hit(int Time, int Volume, string Default, string? Custom);
    private static int Int(string? s,int fallback=0) => int.TryParse(s,out var n)?n:fallback;
    private static double Num(string? s,double fallback) => double.TryParse(s,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:fallback;
    internal static IEnumerable<Hit> Read(string[] lines,string folder,bool ignoreHitnormal = false)
    {
        string section="";
        int bank=1,index=0,volume=100;
        double multiplier=1.4,beat=500,velocity=1;
        var points=new List<string[]>();
        var objects=new List<string[]>();
        foreach(var raw in lines)
        {
            string line=raw.Trim();
            if(line.StartsWith('[')){section=line;continue;}
            if(line.Length==0||line.StartsWith("//"))continue;
            if(section=="[General]" && line.StartsWith("SampleSet:")) bank=line.Split(':')[1].Trim() switch {"Soft"=>2,"Drum"=>3,_=>1};
            if(section=="[Difficulty]" && line.StartsWith("SliderMultiplier:")) multiplier=Num(line.Split(':')[1],1.4);
            if(section=="[TimingPoints]")points.Add(line.Split(','));
            if(section=="[HitObjects]")objects.Add(line.Split(','));
        }
        int defaultBank=bank, point=0;
        var candidates=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in objects.Where(f=>f.Length>=5).OrderBy(f=>Int(f[2])))
        {
            int time=Int(f[2]),type=Int(f[3]);
            while(point<points.Count && Num(points[point][0],0)<=time+5)
            {
                var p=points[point++];
                int b=Int(p.ElementAtOrDefault(3)); bank=b is >=1 and <=3?b:defaultBank;
                index=Int(p.ElementAtOrDefault(4));volume=Int(p.ElementAtOrDefault(5),100);
                double length=Num(p.ElementAtOrDefault(1),500);
                if(length>0){beat=length;velocity=1;}else if(length<0)velocity=Math.Clamp(-100/length,.1,10);
            }
            bool slider=(type&2)!=0, hold=(type&128)!=0, spinner=(type&8)!=0;
            string sample=f.ElementAtOrDefault(slider?10:spinner?6:5)??"";
            if(hold)sample=sample.Contains(':')?sample.Split(':',2)[1]:"";
            var spec=sample.Split(':',5);
            int repeats=slider?Math.Clamp(Int(f.ElementAtOrDefault(6),1),1,9000):0;
            var edges=(f.ElementAtOrDefault(8)??"").Split('|');
            var sets=(f.ElementAtOrDefault(9)??"").Split('|');
            for(int node=0;node<=repeats;node++)
            {
                var edge=(sets.ElementAtOrDefault(node)??"").Split(':');
                int normal=Int(edge[0]); if(normal==0)normal=Int(spec[0]); if(normal==0)normal=bank;
                int addition=Int(edge.ElementAtOrDefault(1)); if(addition==0)addition=Int(spec.ElementAtOrDefault(1));if(addition==0)addition=normal;
                int suffix=Int(spec.ElementAtOrDefault(2));if(suffix==0)suffix=index;
                int vol=Int(spec.ElementAtOrDefault(3));if(vol==0)vol=volume;
                int flags=slider?Int(edges.ElementAtOrDefault(node),node==0?Int(f[4]):0):Int(f[4]);
                int at=spinner?Int(f.ElementAtOrDefault(5),time):time+(int)Math.Round(node*Num(f.ElementAtOrDefault(7),0)*beat/(100*Math.Max(.1,multiplier)*velocity));
                foreach(var (flag,kind) in new[]{(0,"normal"),(2,"whistle"),(4,"finish"),(8,"clap")})
                {
                    if(flag!=0 && (flags&flag)==0)continue;
                    string name=((flag==0?normal:addition) switch {2=>"soft",3=>"drum",_=>"normal"})+"-hit"+kind;
                    string? custom=null;
                    if(flag==0 && !slider && spec.ElementAtOrDefault(4) is {Length:>0} exact && File.Exists(OsuImport.Asset(folder,exact))) custom=exact;
                    else if(flag==0 && ignoreHitnormal) continue;
                    else if(suffix>0){
                        string stem=name+(suffix==1?"":suffix.ToString(CultureInfo.InvariantCulture));
                        if(!candidates.TryGetValue(stem,out custom))
                            candidates[stem]=custom=new[]{".wav",".ogg",".mp3"}.Select(ext=>stem+ext).FirstOrDefault(file=>File.Exists(OsuImport.Asset(folder,file)));
                    }
                    yield return new(at,Math.Clamp(vol,0,100),name+".wav",custom);
                }
            }
        }
    }

    internal static async Task Render(MediaToolchain tools,string root,OsuDifficulty diff,string output,double seconds,bool ignoreHitnormal,CancellationToken ct)
    {
        var hits=Read(await File.ReadAllLinesAsync(OsuImport.Asset(root,diff.File),ct),root,ignoreHitnormal)
            .Where(h=>h.Time>=0 && h.Time<seconds*1000).OrderBy(h=>h.Time).ToArray();
        var samples=new Dictionary<string,float[]>(StringComparer.OrdinalIgnoreCase);
        string PathFor(Hit h)=>h.Custom!=null?OsuImport.Asset(root,h.Custom):Path.Combine(AppContext.BaseDirectory,"Resources","OsuHitsounds",h.Default);
        string scratch=output+".sample";
        try{
            foreach(var path in hits.Select(PathFor).Distinct(StringComparer.OrdinalIgnoreCase)){
                await MediaProcess.RunAsync(tools.FfmpegPath,["-nostdin","-v","error","-y","-i",path,"-ar","48000","-ac","2","-f","f32le",scratch],ct);
                samples[path]=MemoryMarshal.Cast<byte,float>(await File.ReadAllBytesAsync(scratch,ct)).ToArray();
            }
            using var stream=File.Create(output);
            var active=new List<(long Start,float[] Samples,float Gain)>();
            int next=0;
            long length=(long)Math.Ceiling(seconds*48000)*2;
            var block=new float[8192];
            for(long offset=0;offset<length;offset+=block.Length){
                ct.ThrowIfCancellationRequested();
                Array.Clear(block);
                int count=(int)Math.Min(block.Length,length-offset);
                while(next<hits.Length && hits[next].Time*96L<offset+count){
                    var h=hits[next++];active.Add((h.Time*96L,samples[PathFor(h)],h.Volume/100f));
                }
                foreach(var a in active){
                    long start=Math.Max(offset,a.Start),end=Math.Min(offset+count,a.Start+a.Samples.Length);
                    for(long i=start;i<end;i++)block[i-offset]+=a.Samples[i-a.Start]*a.Gain;
                }
                active.RemoveAll(a=>a.Start+a.Samples.Length<=offset+count);
                stream.Write(MemoryMarshal.AsBytes(block.AsSpan(0,count)));
            }
        }finally{File.Delete(scratch);}
    }
}
