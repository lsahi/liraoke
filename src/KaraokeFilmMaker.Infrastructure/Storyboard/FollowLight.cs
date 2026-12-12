using System.Numerics;
using System.Windows;
using System.Windows.Media;
using KaraokeFilmMaker.Domain.Projects;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

public sealed class FollowLight
{
    private sealed record Segment(Track Track, double Start, double End, double[] Times, Vector2[] Points)
    {
        public Point Position(double time)
        {
            int index = Array.BinarySearch(Times,time);
            Vector2 value;
            if (index >= 0) value = Points[index];
            else
            {
                int right = ~index;
                if (right == 0 || right == Times.Length) value = Points[Math.Clamp(right,0,Times.Length-1)];
                else
                {
                    float u = (float)((time-Times[right-1])/(Times[right]-Times[right-1]));
                    value = Vector2.Lerp(Points[right-1],Points[right],u*u*(3-2*u));
                }
            }
            return new Point(value.X+64,value.Y+48);
        }
    }
    private readonly List<Segment> segments = [];
    private sealed record Impact(double Time, Point Center, double Opacity);
    private Impact[] impacts = [];
    private static readonly object Gate = new();
    private static (string Map, string Script, Task<FollowLight> Task)? last;

    public static Task<FollowLight>? Load(string? setRoot, KaraokeProject? project)
    {
        if (setRoot == null || project?.ShowFollowLight != true || project.StoryboardDifficulty is not int index ||
            project.OsuDifficulties.ElementAtOrDefault(index) is not { } difficulty || project.StoryboardScript is not { } script) return null;
        string map = OsuImport.Asset(OsuImport.Asset(setRoot,"storyboard"),difficulty.File);
        lock (Gate)
        {
            if (last is { } cached && cached.Map == map && cached.Script == script) return cached.Task;
            var task = Task.Run(() => Build(map, script));
            last = (map,script,task);
            return task;
        }
    }

    private static FollowLight Build(string map,string script)
    {
        var result = new FollowLight();
        var ranges = new Dictionary<Track,List<(double Start,double End)>>();
        var anchors = new Dictionary<Track,SortedDictionary<double,Vector2>>();
        var byNote = new Dictionary<int,Impact>();
        OsuFollowAnalysis.Analyze(map,script,(track,hit,end,alongSlider) => {
            if (end < hit.Start) return;
            double opacity = track.Opacity(hit.Start);
            if (opacity > 0 && (!byNote.TryGetValue(hit.Id, out var previous) || previous.Opacity < opacity))
                byNote[hit.Id] = new(hit.Start, new Point(hit.Head.X + 64, hit.Head.Y + 48), opacity);
            if (!ranges.TryGetValue(track,out var list)) ranges[track]=list=[];
            if (!anchors.TryGetValue(track,out var keys)) anchors[track]=keys=[];
            list.Add((hit.Start,end));
            keys[hit.Start] = hit.Head;
            if (alongSlider && hit.Path is {} path)
            {
                for (int span=0; span<hit.Spans; span++)
                {
                    double duration=(end-hit.Start)/hit.Spans;
                    int steps=Math.Max(1,(int)Math.Ceiling(duration/16));
                    for (int i=1;i<=steps;i++)
                    {
                        double u=(double)i/steps;
                        keys[hit.Start+(span+u)*duration]=path.At(span%2==0 ? u : 1-u);
                    }
                }
            }
        });
        foreach (var (track,list) in ranges)
        {
            var ordered = list.OrderBy(r=>r.Start).ToArray();
            var keys = anchors[track].ToArray();
            int i=0;
            foreach (var group in Merge(ordered))
            {
                var times=new List<double>();
                var points=new List<Vector2>();
                // Copy only anchors within this continuous follow interval.
                while (i<keys.Length && keys[i].Key<group.Start) i++;
                while (i<keys.Length && keys[i].Key<=group.End+.000001)
                {
                    var key=keys[i++];
                    times.Add(key.Key);
                    points.Add(key.Value);
                }
                if(times.Count>0) result.segments.Add(new(track,group.Start,group.End,times.ToArray(),points.ToArray()));
            }
        }
        result.impacts = byNote.Values.OrderBy(hit => hit.Time).ToArray();
        return result;
    }

    private static IEnumerable<(double Start,double End)> Merge((double Start,double End)[] ranges)
    {
        var current=ranges[0];
        foreach(var range in ranges.Skip(1))
        {
            if(range.Start<=current.End) current.End=Math.Max(current.End,range.End);
            else { yield return current; current=range; }
        }
        yield return current;
    }

    private static readonly RadialGradientBrush Glow = CreateGlow();
    private static RadialGradientBrush CreateGlow()
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new(Color.FromArgb(200,255,253,242),0));
        brush.GradientStops.Add(new(Color.FromArgb(155,255,248,221),.22));
        brush.GradientStops.Add(new(Color.FromArgb(43,255,239,199),.55));
        brush.GradientStops.Add(new(Color.FromArgb(0,255,239,199),1));
        brush.Freeze();
        return brush;
    }

    internal void Draw(DrawingContext dc,double ms)
    {
        DrawImpacts(dc, ms);
        Segment? active = null;
        double brightest = 0;
        foreach (var s in segments)
        {
            if (ms<s.Start || ms>=s.End) continue;
            double opacity = s.Track.Opacity(ms) * Math.Clamp((ms-s.Start)/35,0,1) * Math.Clamp((s.End-ms)/100,0,1);
            if (opacity>brightest) { brightest=opacity; active=s; }
        }
        if (active==null) return;
        // Reconstruct the last 110 ms from song time so seeking and exporting match playback.
        const int steps=14;
        Point previous=active.Position(Math.Max(active.Start,ms-110));
        for(int i=1;i<=steps;i++)
        {
            double age=110*(1-(double)i/steps);
            double sample=Math.Max(active.Start,ms-age);
            var point=active.Position(sample);
            if ((point-previous).LengthSquared>.01)
            {
                double strength=(double)i/steps;
                var pen=new Pen(Brushes.PaleGoldenrod,1+2.2*strength)
                    {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                dc.PushOpacity(.26*strength*strength*Math.Min(brightest,active.Track.Opacity(sample)));
                dc.DrawLine(pen,previous,point);
                dc.Pop();
            }
            previous=point;
        }
        var pos=active.Position(ms);
        dc.PushOpacity(brightest*.9);
        dc.DrawEllipse(Glow,null,pos,11,11);
        dc.Pop();
    }

    private void DrawImpacts(DrawingContext dc, double ms)
    {
        const double duration = 150;
        int low = 0, high = impacts.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (impacts[mid].Time <= ms - duration) low = mid + 1;
            else high = mid;
        }
        for (int i = low; i < impacts.Length && impacts[i].Time <= ms; i++)
        {
            var hit = impacts[i];
            double progress = (ms - hit.Time) / duration;
            double radius = 7 + 10 * progress * (2 - progress);
            double size = 3 - progress;
            dc.PushOpacity(hit.Opacity * .8 * (1 - progress) * (1 - progress));
            for (int j = 0; j < 6; j++)
            {
                double angle = j * Math.Tau / 6 + progress * .34;
                var point = hit.Center + new System.Windows.Vector(radius * Math.Cos(angle), radius * Math.Sin(angle));
                dc.DrawEllipse(Glow, null, point, size, size);
            }
            dc.Pop();
        }
    }
}
