using System.Globalization;
using System.Numerics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Transforms;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

internal static class OsuFollowAnalysis
{
    private static double Number(string s)=>double.Parse(s,CultureInfo.InvariantCulture);
    internal static (Hit[] selected, Dictionary<int,List<Evidence>> matches) Analyze(string map, string? script=null, Action<Track,Hit,double,bool>? segment=null)
    {
        var lines = File.ReadAllLines(map);
        string section = "";
        double multiplier = 1.4;
        var timing = new List<(double Time, double Beat, bool Red)>();
        var objects = new List<Hit>();
        for (int i = 0; i < lines.Length; i++)
        {
            string row = lines[i].Trim();
            if (row.StartsWith('[')) { section = row; continue; }
            if (row == "" || row.StartsWith("//")) continue;
            if (section == "[Difficulty]" && row.StartsWith("SliderMultiplier:")) multiplier = Number(row.Split(':')[1]);
            if (section == "[General]" && row.StartsWith("Mode:") && int.Parse(row.Split(':')[1]) != 0)
                { if (segment != null) return ([], new()); throw new InvalidDataException("Only osu!standard playfield geometry is supported."); }
            var f = row.Split(',');
            if (section == "[TimingPoints]") timing.Add((Number(f[0]), Number(f[1]), f.Length < 7 || f[6]=="1"));
            if (section != "[HitObjects]") continue;
            Vector2 head = new((float)Number(f[0]), (float)Number(f[1]));
            var start = Number(f[2]); int flags = int.Parse(f[3]);
            string type = (flags & 2)!=0 ? "slider" : (flags & 8)!=0 ? "spinner" : "note";
            double end = start; SliderPath? path = null; int spans = 1;
            if (type == "slider")
            {
                double beat = 500, sv = 1;
                foreach (var p in timing.Where(t => t.Time <= start).OrderBy(t=>t.Time))
                    if (p.Red) { beat=p.Beat; sv=1; } else sv = p.Beat < 0 ? Math.Clamp(-100/p.Beat,0.1,10) : 1;
                spans = int.Parse(f[6]); double length = Number(f[7]);
                end += length * spans * beat / (100 * multiplier * sv);
                path = new SliderPath(head, f[5], length);
            }
            else if (type=="spinner") end = Number(f[5]);
            objects.Add(new(objects.Count+1,i+1,row,type,start,end,head,path,spans));
        }
        string[] files = script != null ? [map] : [map,..Directory.GetFiles(Path.GetDirectoryName(map)!, "*.osb").Order(StringComparer.OrdinalIgnoreCase)];
        var matches = new Dictionary<int,List<Evidence>>();
        foreach (string file in files)
        {
            var scene = OsuScene.Parse(script ?? File.ReadAllText(file));
            for(int i=0;i<scene.Sprites.Count;i++)
            {
                var sprite = scene.Sprites[i];
                var track = new Track(sprite);
                if (!track.Moves) continue;
                var source = new Source(Path.GetFileName(file), i+1, sprite.Path);
                var chain = new List<Hit>();
                void Add(Hit h,string kind,int samples,double metric)
                {
                    if (!matches.TryGetValue(h.Id,out var list)) matches[h.Id]=list=[];
                    list.Add(new(source,kind,samples,Math.Round(metric,2)));
                }
                void Flush()
                {
                    if (chain.Count>=3 && chain.Select(h=>h.Head).Distinct().Count()>=3 && chain.Any(h=>Vector2.Distance(h.Head,chain[0].Head)>=48 && Vector2.Distance(track.At(h.Start),track.At(chain[0].Start))>=32))
                        for (int k = 0; k < chain.Count; k++)
                        {
                            var h = chain[k];
                            Add(h,"note-sequence",chain.Count,Vector2.Distance(track.At(h.Start),h.Head));
                            double next = k+1 < chain.Count ? chain[k+1].Start : double.PositiveInfinity;
                            segment?.Invoke(track, h, Math.Min(track.End, next-h.Start <= 650 ? next+60 : h.Start+140), false);
                        }
                    chain.Clear();
                }
                foreach (var h in objects)
                {
                    if (h.Start>track.End) break;
                    if(h.End<track.Start) continue;
                    bool near = h.Type!="spinner" && h.Start>=track.Start && Vector2.Distance(track.At(h.Start),h.Head)<=20;
                    if (!near || chain.Count>0 && h.Start-chain[^1].End>1000) Flush();
                    if(near) chain.Add(h);
                    if(h.Start<track.Start || h.End>track.End+2 || h.End-h.Start<100) continue;
                    int n=Math.Clamp((int)Math.Ceiling((h.End-h.Start)/45)+1,5,500);
                    if(h.Path is {} path)
                    {
                        var errors=new List<double>(); double extent=0;
                        for(int k=0;k<n;k++){
                            double f=(double)k/(n-1), u=f*h.Spans%2;
                            Vector2 target=path.At(u<=1?u:2-u);
                            extent=Math.Max(extent,Vector2.Distance(h.Head,target));
                            errors.Add(Vector2.Distance(track.At(h.Start+(h.End-h.Start)*f),target));
                        }
                        errors.Sort(); double p90=errors[(int)Math.Ceiling(.9*n)-1];
                        if(extent>=32 && p90<=22) { Add(h,"slider-path",n,p90); segment?.Invoke(track,h,h.End,true); }
                    }
                    if(h.Type=="spinner"){
                        // A spinner has a centre and duration, but no authored cursor trajectory.
                        // Require a sustained orbit synchronized to this spinner's interval.
                        if(!track.HasMotionBoundary(h.Start,120)||!track.HasMotionBoundary(h.End,120)) continue;
                        var rays=Enumerable.Range(0,n).Select(k=>track.At(h.Start+(h.End-h.Start)*k/(n-1))-h.Head).ToArray();
                        double radius=rays.Average(v=>v.Length());
                        if(radius<20 || rays.Any(v=>Math.Abs(v.Length()-radius)>radius*.35)) continue;
                        double angle=0;
                        for(int k=1;k<n;k++) angle+=Math.Atan2(rays[k-1].X*rays[k].Y-rays[k-1].Y*rays[k].X,Vector2.Dot(rays[k-1],rays[k]));
                        if(Math.Abs(angle)>=Math.PI*1.5) Add(h,"spinner-orbit-candidate",n,Math.Abs(angle)*180/Math.PI);
                    }
                }
                Flush();
            }
        }
        var selected=objects.Where(h=>matches.ContainsKey(h.Id)).ToArray();
        return (selected,matches);
    }
}
record Source(string File,int SpriteIndex,string Texture);
record Evidence(Source Sprite,string Kind,int Samples,double Metric);
record Hit(int Id,int Line,string Raw,string Type,double Start,double End,Vector2 Head,SliderPath? Path,int Spans);
sealed class Track(OsuSprite sprite)
{
    readonly OsuCommand[] x=sprite.Commands.Where(c=>c.Kind is "MX" or "M").ToArray();
    readonly OsuCommand[] y=sprite.Commands.Where(c=>c.Kind is "MY" or "M").ToArray();
    readonly OsuCommand[] fades=sprite.Commands.Where(c=>c.Kind=="F").ToArray();
    public double Opacity(double t)=>Math.Clamp(Axis(fades,t,false,1),0,1);
    public bool Moves=>x.Length+y.Length>0;
    public double Start=>sprite.Commands[0].Start;
    public double End=>sprite.LastTime;
    public bool HasMotionBoundary(double t,double tolerance)=>x.Concat(y).Any(c=>Math.Abs(c.Start-t)<=tolerance||Math.Abs(c.End-t)<=tolerance);
    public Vector2 At(double t)=>new((float)Axis(x,t,false,sprite.X)-64,(float)Axis(y,t,true,sprite.Y)-48);
    static double Axis(OsuCommand[] cues,double time,bool vertical,double fallback){
        if(cues.Length==0)return fallback;
        int lo=0,hi=cues.Length;
        while(lo<hi){int mid=(lo+hi)/2;if(cues[mid].Start<=time)lo=mid+1;else hi=mid;}
        var c=cues[Math.Max(0,lo-1)];int i=vertical && c.Kind=="M"?1:0;
        double f=c.End==c.Start?(time<c.Start?0:1):Math.Clamp((time-c.Start)/(c.End-c.Start),0,1);
        f=new DefaultEasingFunction((Easing)c.Easing).ApplyEasing(f);
        return c.From[i]+(c.To[i]-c.From[i])*f;
    }
}
