using System.Numerics;

namespace KaraokeFilmMaker.Infrastructure.Storyboard;

sealed class SliderPath
{
    readonly List<Vector2> points=[];
    readonly List<double> distances=[];
    readonly double length;
    public SliderPath(Vector2 head,string spec,double length)
    {
        this.length=length;
        var tokens=spec.Split('|');
        var controls=new List<Vector2>{head};
        foreach(var token in tokens.Skip(1)){
            var xy=token.Split(':');
            if(xy.Length!=2) throw new InvalidDataException("Unsupported slider control: "+token);
            controls.Add(new(float.Parse(xy[0],System.Globalization.CultureInfo.InvariantCulture),float.Parse(xy[1],System.Globalization.CultureInfo.InvariantCulture)));
        }
        points.Add(head);
        if(tokens[0]=="L") points.AddRange(controls.Skip(1));
        else if(tokens[0]=="C"){
            for(int i=0;i<controls.Count-1;i++){
                var a=controls[Math.Max(0,i-1)];var b=controls[i];var c=controls[i+1];
                var d=i+2<controls.Count?controls[i+2]:2*c-b;
                for(int j=1;j<=50;j++){
                    float t=j/50f;
                    points.Add(.5f*(2*b+(-a+c)*t+(2*a-5*b+4*c-d)*t*t+(-a+3*b-3*c+d)*t*t*t));
                }
            }
        }
        else if(tokens[0]!="P" || controls.Count!=3 || !Arc(controls[0],controls[1],controls[2])){
            int begin=0;
            for(int i=1;i<controls.Count;i++){
                if(i<controls.Count-1 && controls[i]!=controls[i+1])continue;
                Bezier(controls.GetRange(begin,i-begin+1).ToArray(),0);begin=i+1;
            }
        }
        distances.Add(0);
        for(int i=1;i<points.Count;i++)distances.Add(distances[^1]+Vector2.Distance(points[i-1],points[i]));
        if(distances[^1]<length && points.Count>1){
            var direction=points[^1]-points[^2];
            if(direction.LengthSquared()>0){points.Add(points[^1]+Vector2.Normalize(direction)*(float)(length-distances[^1]));distances.Add(length);}
        }
    }
    void Bezier(Vector2[] p,int depth){
        var a=p[0];var b=p[^1];var delta=b-a;
        bool flat=true;
        foreach(var q in p){
            float u=delta.LengthSquared()==0?0:Math.Clamp(Vector2.Dot(q-a,delta)/delta.LengthSquared(),0,1);
            if(Vector2.DistanceSquared(q,a+u*delta)>.16){flat=false;break;}
        }
        if(flat||depth>=15){points.Add(b);return;}
        var left=new Vector2[p.Length];var right=new Vector2[p.Length];
        for(int i=0;i<p.Length;i++){
            left[i]=p[0];right[^(i+1)]=p[p.Length-i-1];
            for(int j=0;j<p.Length-i-1;j++)p[j]=(p[j]+p[j+1])*.5f;
        }
        Bezier(left,depth+1);Bezier(right,depth+1);
    }
    bool Arc(Vector2 a,Vector2 b,Vector2 c){
        var u=b-a;var v=c-a;
        double det=2*(u.X*v.Y-u.Y*v.X);if(Math.Abs(det)<.001)return false;
        var centre=a+new Vector2((float)((u.LengthSquared()*v.Y-v.LengthSquared()*u.Y)/det),(float)((u.X*v.LengthSquared()-v.X*u.LengthSquared())/det));
        double Angle(Vector2 p)=>Math.Atan2(p.Y-centre.Y,p.X-centre.X);
        double start=Angle(a),sweep=(Angle(c)-start+Math.Tau)%Math.Tau;
        if((Angle(b)-start+Math.Tau)%Math.Tau>sweep)sweep-=Math.Tau;
        float radius=Vector2.Distance(a,centre);int steps=Math.Clamp((int)Math.Ceiling(radius*Math.Abs(sweep)/2),2,4096);
        for(int i=1;i<=steps;i++){double t=start+sweep*i/steps;points.Add(centre+new Vector2((float)Math.Cos(t),(float)Math.Sin(t))*radius);}
        return true;
    }
    public Vector2 At(double fraction){
        double d=Math.Min(length*fraction,distances[^1]);int i=distances.BinarySearch(d);
        if(i>=0)return points[i];i=~i;
        return Vector2.Lerp(points[i-1],points[i],(float)((d-distances[i-1])/(distances[i]-distances[i-1])));
    }
}
