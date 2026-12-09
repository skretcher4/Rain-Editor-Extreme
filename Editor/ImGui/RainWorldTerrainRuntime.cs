using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 Watcher terrain runtime.
// Literal behavioral port of TerrainManager, TerrainCurve, LocalTerrainCurve,
// SuperSlope and CurvedSlope.  This is intentionally independent of the baked
// room tile terrain: Watcher terrain is continuous geometry layered on top of it.
internal static class RainWorldTerrainRuntime
{
    internal abstract class TerrainModel
    {
        internal abstract bool BurrowAllowed { get; }
        internal abstract Vector2 Snap(Vector2 center,float radius,out Vector2 normal,Vector2? lastCenter=null);
        internal abstract bool ObstructsTile(int x,int y);
        internal abstract float GetCoverage(int x,int y);
    }

    internal sealed class CurveModel : TerrainModel
    {
        internal IntegratedDevToolsState.ObjectInstance Source;
        internal bool Local,Drawable;
        internal float MinDepth,MaxDepth=35f,Bottom=float.NegativeInfinity,StartX,EndX,SegmentWidth;
        internal Vector2[] Front=Array.Empty<Vector2>(),Back=Array.Empty<Vector2>(),Collision=Array.Empty<Vector2>();
        internal int Segments=>Collision?.Length??0;
        internal override bool BurrowAllowed=>true;

        internal Vector2 SnapX(float x)
        {
            if(Segments<2)return new Vector2(x,-10000f);
            int i=Math.Clamp((int)((x-StartX)/SegmentWidth),0,Segments-2);
            Vector2 a=Collision[i],b=Collision[i+1];
            return Vector2.Lerp(a,b,InvLerp(a.X,b.X,x));
        }
        internal Vector2 SnapDepth(float x,float depth)
        {
            if(Segments<2)return new Vector2(x,-10000f);
            int i=Math.Clamp((int)((x-StartX)/SegmentWidth),0,Segments-2);
            Vector2 a=Vector2.Lerp(Front[i],Back[i],depth),b=Vector2.Lerp(Front[i+1],Back[i+1],depth);
            return Vector2.Lerp(a,b,InvLerp(a.X,b.X,x));
        }
        // TerrainCurve.Cast: horizontal swept-circle query used by Watcher terrain consumers.
        internal Vector2 Cast(Vector2 center,float radius,float endX,out Vector2 normal)
        {
            normal=Vector2.Zero;if(Segments<2||SegmentWidth<=0)return new Vector2(endX,center.Y);
            int first,last,step;if(endX>center.X){first=(int)MathF.Floor((center.X-StartX)/SegmentWidth);last=(int)MathF.Ceiling((endX-StartX+radius)/SegmentWidth);step=1;}else{first=(int)MathF.Ceiling((center.X-StartX)/SegmentWidth);last=(int)MathF.Floor((endX-StartX-radius)/SegmentWidth);step=-1;}
            if(first!=last&&((last>first)!=(step>0)))return new Vector2(endX,center.Y);
            float hit=float.NaN;
            for(int i=first;i!=last+step;i+=step)
            {
                if(i<0||i>=Segments-1)continue;Vector2 p0=Collision[i],p1=Collision[i+1];if(p1.Y<p0.Y){Vector2 q=p0;p0=p1;p1=q;}Vector2 v=SafeNorm(p0-p1);if(v.LengthSquared()<.000001f||MathF.Sign(v.X)!=-step||MathF.Abs(v.Y)<.000001f)continue;
                float y=Math.Clamp(center.Y-step*radius*v.X,p0.Y,p1.Y);float sq=Math.Max(0,radius*radius-(center.Y-y)*(center.Y-y));float x=(y-p0.Y)*v.X/v.Y+p0.X-step*MathF.Sqrt(sq);
                if(float.IsNaN(hit)||(step>0?hit<x:hit>x)){hit=x;normal=Perp(v);}
            }
            return new Vector2(float.IsNaN(hit)?endX:hit,center.Y);
        }
        internal override Vector2 Snap(Vector2 center,float radius,out Vector2 normal,Vector2? lastCenter=null)
        {
            normal=Vector2.Zero;if(Segments<2||SegmentWidth<=0)return center;
            int val1=(int)MathF.Floor((center.X-StartX-radius)/SegmentWidth);
            int val2=(int)MathF.Ceiling((center.X-StartX+radius)/SegmentWidth);
            float f=float.NaN;
            if((lastCenter??center).Y<Bottom+radius && StartX-radius<center.X && center.X<EndX+radius)
            {
                if(center.Y+radius<Bottom)return center;
                normal=new Vector2(0,-1);return new Vector2(center.X,Bottom-radius);
            }
            for(int i=Math.Max(val1,0);i<=Math.Min(Segments-2,val2);i++)
            {
                Vector2 p=Collision[i],v=SafeNorm(Collision[i+1]-p);if(MathF.Abs(v.X)<.000001f)continue;
                float x=Math.Clamp(center.X+radius*v.Y,p.X,p.X+SegmentWidth);
                float root=MathF.Sqrt(Math.Max(0,radius*radius-(center.X-x)*(center.X-x)));
                float y=(x-p.X)*v.Y/v.X+p.Y+root;
                if(float.IsNaN(f)||y>f){f=y;normal=Perp(v);}
            }
            if(!float.IsNaN(f))center.Y=f;return center;
        }
        internal override bool ObstructsTile(int x,int y)
        {
            if(Segments==0||(x+1)*20f<StartX||EndX<x*20f)return false;
            int a=Math.Clamp((int)MathF.Floor((x*20f-StartX)/SegmentWidth),0,Segments-1);
            int b=Math.Clamp((int)MathF.Ceiling(((x+1)*20f-StartX)/SegmentWidth),0,Segments-1);
            float mid=y*20f+10f;
            for(int i=a;i<=b;i++)if(Collision[i].Y>mid&&mid>Bottom)return true;
            return false;
        }
        internal override float GetCoverage(int x,int y)
        {
            if(Segments==0||(x+1)*20f<StartX||EndX<x*20f)return 0;
            float sum=0,lo=y*20f;
            int a=Math.Clamp((int)MathF.Floor((x*20f-StartX)/SegmentWidth),0,Segments-1);
            int b=Math.Clamp((int)MathF.Ceiling(((x+1)*20f-StartX)/SegmentWidth),0,Segments-1);
            for(int i=a;i<=b;i++)
            {
                sum+=Math.Clamp(Collision[i].Y-lo,0,20)/20f;
                if(lo<Bottom)sum-=(Bottom-lo)/20f;
            }
            return sum/Math.Max(1,b-a+1);
        }
    }

    internal sealed class SuperSlopeModel : TerrainModel
    {
        internal IntegratedDevToolsState.ObjectInstance Source;
        internal Vector2 A,B;internal float Thickness;
        internal override bool BurrowAllowed=>false;
        internal override Vector2 Snap(Vector2 center,float radius,out Vector2 normal,Vector2? lastCenter=null)
        {
            Vector2 d=B-A;normal=-Perp(SafeNorm(d));if(B.X<A.X)normal=-normal;
            if(center.X-radius<Math.Min(A.X,B.X)||center.X+radius>Math.Max(A.X,B.X)||MathF.Abs(B.X-A.X)<.00001f)return center;
            Vector2 top=Vector2.Lerp(A,B,InvLerp(A.X,B.X,center.X));
            if((lastCenter??center).Y>=top.Y-Thickness*.5f)return top+new Vector2(0,radius);
            normal=-normal;
            return Vector2.Lerp(A-new Vector2(0,Thickness),B-new Vector2(0,Thickness),InvLerp(A.X,B.X,center.X))-new Vector2(0,radius);
        }
        internal override float GetCoverage(int x,int y)
        {
            int total=0;
            for(int i=0;i<20;i++)
            {
                Vector2 q=new(x*20f+i,y*20f);
                if(Math.Min(A.X,B.X)<=q.X&&q.X<=Math.Max(A.X,B.X)&&MathF.Abs(B.X-A.X)>.00001f)
                {
                    Vector2 t=Vector2.Lerp(A,B,InvLerp(A.X,B.X,q.X));float n=q.Y-t.Y;
                    if(n>=-Thickness)total+=(int)Math.Clamp(20f-n,0,20);
                    else total+=(int)Math.Clamp(20f-(-Thickness-n),0,20);
                }
            }
            return total/400f;
        }
        internal override bool ObstructsTile(int x,int y)
        {
            Vector2 q=new(x*20f,y*20f);
            if(q.X+20<Math.Min(A.X,B.X)||Math.Max(A.X,B.X)<q.X||MathF.Abs(B.X-A.X)<.00001f)return false;
            Vector2 p1=Vector2.Lerp(A,B,InvLerp(A.X,B.X,q.X));
            Vector2 p2=Vector2.Lerp(A,B,InvLerp(A.X,B.X,q.X+20));
            float lo=Math.Min(p1.Y,p2.Y)-Thickness+8,hi=Math.Max(p1.Y,p2.Y)-8;
            return q.Y+20>hi&&q.Y<hi || q.Y>lo&&q.Y+20<hi || q.Y<lo&&q.Y+20>lo;
        }
    }

    internal sealed class CurvedSlopeModel : TerrainModel
    {
        internal IntegratedDevToolsState.ObjectInstance Source;
        internal float StartX,EndX,SegmentWidth=5f,Thickness;internal Vector2[] P=Array.Empty<Vector2>();
        internal override bool BurrowAllowed=>false;
        internal override Vector2 Snap(Vector2 center,float radius,out Vector2 normal,Vector2? lastCenter=null)
        {
            normal=Vector2.Zero;if(P.Length<2)return center;
            int a=(int)MathF.Floor((center.X-StartX-radius)/SegmentWidth),b=(int)MathF.Ceiling((center.X-StartX+radius)/SegmentWidth);float f=float.NaN;
            int near=Math.Min(Math.Max((int)MathF.Round((center.X-StartX)/SegmentWidth),0),P.Length-1);
            bool lower=P[near].Y-Thickness*.5f>(lastCenter??center).Y;
            for(int i=Math.Max(a,0);i<=Math.Min(P.Length-2,b);i++)
            {
                Vector2 p=P[i],v=SafeNorm(P[i+1]-p);
                if(lower){p.Y-=Thickness;v=-v;}if(MathF.Abs(v.X)<.000001f)continue;
                float x=Math.Clamp(center.X+radius*v.Y,p.X,p.X+SegmentWidth);
                float root=MathF.Sqrt(Math.Max(0,radius*radius-(center.X-x)*(center.X-x)));if(lower)root=-root;
                float y=(x-p.X)*v.Y/v.X+p.Y+root;
                if(float.IsNaN(f)||(!lower&&y>f)||(lower&&y<f)){f=y;normal=Perp(v);}
            }
            if(!float.IsNaN(f))center.Y=f;return center;
        }
        internal override bool ObstructsTile(int x,int y)
        {
            if(P.Length==0||(x+2)*20f<StartX||EndX<(x-1)*20f)return false;
            int a=Math.Clamp((int)MathF.Floor((x*20f-StartX)/SegmentWidth),0,P.Length-1);
            int b=Math.Clamp((int)MathF.Ceiling(((x+1)*20f-StartX)/SegmentWidth),0,P.Length-1);
            float mid=y*20f+10f;
            for(int i=a;i<=b;i++)if(P[i].Y>mid&&mid>P[i].Y-Thickness)return true;
            return false;
        }
        internal override float GetCoverage(int x,int y)
        {
            if(P.Length==0||(x+1)*20f<StartX||EndX<x*20f)return 0;
            float sum=0,lo=y*20f,hi=lo+20;
            int a=Math.Clamp((int)MathF.Floor((x*20f-StartX)/SegmentWidth),0,P.Length-1);
            int b=Math.Clamp((int)MathF.Ceiling(((x+1)*20f-StartX)/SegmentWidth),0,P.Length-1);
            for(int i=a;i<=b;i++)sum+=lo>P[i].Y-Thickness?Math.Clamp(P[i].Y-lo,0,20)/20f:Math.Clamp(hi-(P[i].Y-Thickness),0,20)/20f;
            return sum/Math.Max(1,b-a+1);
        }
    }

    internal struct Mid { internal Vector2 Pos; internal float Angle,L1,L2; internal Vector2 D1=>DegVec(Angle+90)*L1; internal Vector2 D2=>DegVec(Angle-90)*L2; }
    internal struct Bez { internal Vector2 A,HA,B,HB; }
    internal sealed class SplineData { internal float Bottom; internal Vector2 PosB,HandleA,HandleB; internal readonly List<Mid> Mids=new(); }

    private static LevelDocument docCache;private static int revCache=int.MinValue;
    private static float depthCache=float.NaN;private static int widthCache=int.MinValue,heightCache=int.MinValue;
    private static readonly List<TerrainModel> models=new();private static readonly List<CurveModel> curves=new();
    internal static IReadOnlyList<TerrainModel> Models=>models;internal static IReadOnlyList<CurveModel> Curves=>curves;internal static CurveModel RoomTerrain{get;private set;}

    internal static void Invalidate(){docCache=null;revCache=int.MinValue;depthCache=float.NaN;widthCache=heightCache=int.MinValue;models.Clear();curves.Clear();RoomTerrain=null;}

    internal static void Ensure(LevelDocument doc)
    {
        var st=IntegratedDevToolsRuntime.State;
        int rev=st?.Revision??int.MinValue;
        float minDepth=st?.Room?.TerrainDepth??-5f;
        int rw=doc==null?int.MinValue:RainWorldRoomSpace.RuntimeWidth(doc),rh=doc==null?int.MinValue:RainWorldRoomSpace.RuntimeHeight(doc);
        if(ReferenceEquals(doc,docCache)&&rev==revCache&&MathF.Abs(minDepth-depthCache)<.00001f&&rw==widthCache&&rh==heightCache)return;
        docCache=doc;revCache=rev;depthCache=minDepth;widthCache=rw;heightCache=rh;models.Clear();curves.Clear();RoomTerrain=null;if(doc==null)return;
        if(st?.Objects==null)return;
        List<IntegratedDevToolsState.ObjectInstance> handles=st.Objects.Where(o=>o!=null&&o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase)).OrderBy(o=>o.Pos.X).ToList();
        CurveModel main=null;
        foreach(var o in st.Objects)
        {
            if(o==null)continue;
            if(o.Type.Equals("TerrainHandle",StringComparison.OrdinalIgnoreCase))
            {
                if(main==null){main=BuildMainCurve(doc,handles,minDepth);models.Add(main);curves.Add(main);RoomTerrain=main;}
            }
            else if(o.Type.Equals("LocalTerrain",StringComparison.OrdinalIgnoreCase))
            {
                var c=BuildLocalCurve(o,minDepth);if(c!=null){models.Add(c);curves.Add(c);}
            }
            else if(o.Type.Equals("SuperSlope",StringComparison.OrdinalIgnoreCase))
            {
                var t=ParseTokens(o.RawData);Vector2 h=new(Parse(t,0,100),Parse(t,1,100));models.Add(new SuperSlopeModel{Source=o,A=o.Pos,B=o.Pos+h,Thickness=Math.Max(10f,Parse(t,2,20))});
            }
            else if(o.Type.Equals("CurvedSlope",StringComparison.OrdinalIgnoreCase))
            {
                var c=BuildCurvedSlope(o);if(c!=null)models.Add(c);
            }
        }
    }

    private static CurveModel BuildMainCurve(LevelDocument doc,List<IntegratedDevToolsState.ObjectInstance> objects,float minDepth)
    {
        float start=-400,end=RainWorldRoomSpace.RuntimeWidth(doc)*20f+400;var c=NewCurve(start,end,float.NegativeInfinity,minDepth);c.Drawable=objects.Count>=2;
        if(objects.Count<2)return c;
        var h=new List<(Vector2 l,Vector2 m,Vector2 r,float ht)>();
        foreach(var o in objects){var t=ParseTokens(o.RawData);float lx=Math.Min(Parse(t,0,-40),0f),rx=Math.Max(Parse(t,2,40),0f);h.Add((o.Pos+new Vector2(lx,Parse(t,1,0)),o.Pos,o.Pos+new Vector2(rx,Parse(t,3,0)),Parse(t,4,20)));}
        for(int i=0;i<c.Segments;i++)
        {
            float x=Lerp(start,end,i/(float)(c.Segments-1));int k=0;while(k<h.Count-2&&h[k+1].m.X<x)k++;
            c.Front[i]=new(x,Normalize(SampleHandle(h[k],h[k+1],x),-10000));
            var a=h[k];var b=h[k+1];a.l.Y+=a.ht;a.m.Y+=a.ht;a.r.Y+=a.ht;b.l.Y+=b.ht;b.m.Y+=b.ht;b.r.Y+=b.ht;
            c.Back[i]=new(x,Normalize(SampleHandle(a,b,x),-10000));
        }
        UpdateCollision(c);return c;
    }
    private static CurveModel BuildLocalCurve(IntegratedDevToolsState.ObjectInstance o,float minDepth)
    {
        if(!TryParseSpline(o.RawData,out var s))return null;var bz=GetBeziers(s,o.Pos);if(bz.Count==0)return null;
        float start=bz[0].A.X,end=bz[^1].B.X;if(end<=start+.001f)return null;
        var c=NewCurve(start,end,o.Pos.Y-Math.Max(0f,s.Bottom),minDepth);c.Source=o;c.Local=true;c.Drawable=true;int k=0;
        for(int i=0;i<c.Segments;i++)
        {
            float x=Lerp(start,end,i/(float)(c.Segments-1));while(k<bz.Count-1&&bz[k].B.X<x)k++;
            c.Front[i]=new(x,Normalize(BezierYAtX(bz[k],x),-10000));
            var back=bz[k];back.A.Y+=50;back.B.Y+=50;
            c.Back[i]=new(x,Normalize(BezierYAtX(back,x),-10000));
        }
        UpdateCollision(c);return c;
    }
    private static CurvedSlopeModel BuildCurvedSlope(IntegratedDevToolsState.ObjectInstance o)
    {
        if(!TryParseSpline(o.RawData,out var s))return null;var bz=GetBeziers(s,o.Pos);if(bz.Count==0)return null;
        float start=bz[0].A.X,end=bz[^1].B.X;int n=(int)((end-start)/5f);if(n<2)return null;
        var c=new CurvedSlopeModel{Source=o,StartX=start,EndX=end,Thickness=Math.Max(0f,s.Bottom),P=new Vector2[n]};int k=0;
        for(int i=0;i<n;i++){float x=Lerp(start,end,i/(float)(n-1));while(k<bz.Count-1&&bz[k].B.X<x)k++;c.P[i]=new(x,Normalize(BezierYAtX(bz[k],x),-10000));}
        return c;
    }
    private static CurveModel NewCurve(float start,float end,float bottom,float minDepth)
    {
        int n=(int)((end-start)/5f)+1;n=Math.Max(2,n);float sw=(end-start)/(n-1);
        return new CurveModel{StartX=start,EndX=end,Bottom=bottom,MinDepth=minDepth,SegmentWidth=sw,Front=new Vector2[n],Back=new Vector2[n],Collision=new Vector2[n]};
    }
    private static void UpdateCollision(CurveModel c){float t=(6f-c.MinDepth)/(c.MaxDepth-c.MinDepth);for(int i=0;i<c.Segments;i++)c.Collision[i]=Vector2.Lerp(c.Front[i],c.Back[i],t);}

    internal static bool TryParseSpline(string raw,out SplineData s)
    {
        s=new SplineData{Bottom=100,PosB=new(100,0),HandleA=new(0,100),HandleB=new(100,-100)};var t=ParseTokens(raw);if(t.Length<5)return false;
        s.Bottom=Parse(t,0,100);if(!TryVec(t[1],out s.PosB)||!TryVec(t[2],out s.HandleA)||!TryVec(t[3],out s.HandleB))return false;
        if(!string.IsNullOrWhiteSpace(t[4]))foreach(string m in t[4].Split('|')){var q=m.Split('^');if(q.Length>=5)s.Mids.Add(new Mid{Pos=new(Parse(q,0),Parse(q,1)),Angle=Parse(q,2),L1=Parse(q,3),L2=Parse(q,4)});}
        return true;
    }
    internal static string SerializeSpline(SplineData s)
    {
        string V(Vector2 v)=>F(v.X)+"^"+F(v.Y);
        return F(s.Bottom)+"~"+V(s.PosB)+"~"+V(s.HandleA)+"~"+V(s.HandleB)+"~"+string.Join("|",s.Mids.Select(m=>$"{F(m.Pos.X)}^{F(m.Pos.Y)}^{F(m.Angle)}^{F(m.L1)}^{F(m.L2)}"));
    }
    internal static List<Bez> GetBeziers(SplineData s,Vector2 origin)
    {
        var r=new List<Bez>();
        for(int i=0;i<=s.Mids.Count;i++)
        {
            Bez b=new();if(i==0){b.A=Vector2.Zero;b.HA=s.HandleA;}else{var m=s.Mids[i-1];b.A=m.Pos;b.HA=m.Pos+m.D2;}
            if(i==s.Mids.Count){b.B=s.PosB;b.HB=s.HandleB;}else{var m=s.Mids[i];b.B=m.Pos;b.HB=m.Pos+m.D1;}
            b.A+=origin;b.HA+=origin;b.B+=origin;b.HB+=origin;r.Add(b);
        }
        return r;
    }
    internal static Vector2 Eval(Bez b,float t){float u=1-t;return b.A*(u*u*u)+b.HA*(3*u*u*t)+b.HB*(3*u*t*t)+b.B*(t*t*t);}
    // RW Custom.BezierYatX is solved iteratively. 16 bisections matches TerrainCurve.Handle.Sample's precision.
    internal static float BezierYAtX(Bez b,float x){float lo=0,hi=1;for(int i=0;i<16;i++){float m=(lo+hi)*.5f;if(Eval(b,m).X<x)lo=m;else hi=m;}return Eval(b,(lo+hi)*.5f).Y;}

    internal static bool ObstructsTile(LevelDocument doc,int x,int y){Ensure(doc);foreach(var t in models)if(t.ObstructsTile(x,y))return true;return false;}
    internal static float GetCoverage(LevelDocument doc,int x,int y){Ensure(doc);float v=0;foreach(var t in models)v=Math.Max(v,t.GetCoverage(x,y));return v;}
    // AItile.Accessibility: CurvedFloor=2, Solid=8, Sand=9. -1 = no TerrainManager override.
    internal static int TileAccessibility(LevelDocument doc,int x,int y)
    {
        Ensure(doc);foreach(var t in models){if(t.ObstructsTile(x,y))return t.BurrowAllowed?9:8;if(t.ObstructsTile(x,y-1))return 2;}return -1;
    }
    internal static bool Contains(LevelDocument doc,Vector2 pos)=>TrySnapToTerrain(doc,pos,0,out _,out _,null,false);

    // BodyChunk.sandSubmersion from Rain World 1.11.8. TerrainManager.SnapToTerrain is queried
    // without burrow filtering, then the chunk center is projected onto the two-radius line
    // going into the terrain along the returned normal.
    internal static float SandSubmersion(LevelDocument doc,Vector2 pos,Vector2 lastPos,float rad)
    {
        Ensure(doc);if(models.Count==0||rad<=.00001f)return 0f;
        Vector2 normal;Vector2 terrain=SnapToTerrain(doc,pos,rad,out normal,lastPos,false);
        if(normal.LengthSquared()<.000001f)return 0f;
        Vector2 b=terrain-2f*rad*normal,ab=b-terrain;float den=ab.LengthSquared();if(den<.000001f)return 0f;
        float t=Math.Clamp(Vector2.Dot(pos-terrain,ab)/den,0f,1f);Vector2 closest=terrain+ab*t;
        return MathF.Abs(terrain.X-b.X)>MathF.Abs(terrain.Y-b.Y)?InvLerp(terrain.X,b.X,closest.X):InvLerp(terrain.Y,b.Y,closest.Y);
    }
    internal static Vector2 SnapToTerrain(LevelDocument doc,Vector2 center,float radius,out Vector2 normal,Vector2? lastCenter=null,bool burrow=false)
    {
        Ensure(doc);normal=Vector2.Zero;float f=float.MinValue,num=float.MinValue;bool flag=false;
        foreach(var t in models)
        {
            if(burrow&&t.BurrowAllowed)continue;
            Vector2 n;Vector2 p=t.Snap(center,radius,out n,lastCenter);if(p==center)continue;
            bool up=RotatedYAbove(p,center,n);
            if(up){if(!flag){normal=n;num=float.MinValue;}else normal+=n;flag=true;}
            float d=MathF.Abs(p.Y-center.Y);if(d>num&&(up||!flag)){if(!flag)normal=n;f=p.Y;num=d;}
        }
        if(normal.LengthSquared()>.000001f)normal=Vector2.Normalize(normal);
        if(!float.IsNaN(f)&&f!=float.MinValue)center.Y=f;
        return center;
    }
    internal static bool TrySnapToTerrain(LevelDocument doc,Vector2 center,float radius,out Vector2 snap,out Vector2 normal,Vector2? lastCenter=null,bool burrow=false)
    {
        snap=SnapToTerrain(doc,center,radius,out normal,lastCenter,burrow);return RotatedYAbove(snap,center,normal);
    }

    // BodyChunk integration: Room.terrain.SnapToTerrain is part of Watcher physical collision and
    // must run in addition to the baked tile collision, not replace it with a coarse tile solid.
    internal static void ResolveBodyChunk(LevelDocument doc,RainWorldBodyChunk ch,RainWorldCreatureInstance creature,float terrainRad)
    {
        Ensure(doc);if(models.Count==0)return;
        Vector2 snap,normal;
        if(!TrySnapToTerrain(doc,ch.Pos,terrainRad,out snap,out normal,ch.LastPos,ch.Burrow))return;
        ch.Pos=snap;ch.TerrainCurveNormal=normal;
        // Literal response block from BodyChunk.CheckVerticalCollision for TerrainCurve contacts.
        const float maxSlideNormalY=.70710677f;
        if(normal.Y<maxSlideNormalY)
        {
            ch.ContactPoint.Y=0;
            float dot=Vector2.Dot(ch.Vel,normal);
            ch.Vel-=normal*Math.Min(0f,dot*(1f+creature.Bounce*.2f));
            Vector2 rhs=new(-normal.Y,normal.X);
            ch.Vel-=Vector2.Dot(ch.Vel,rhs)*Math.Clamp(1f-creature.SurfaceFriction*2f,0f,1f)*rhs;
        }
        else
        {
            ch.ContactPoint.Y=-1;
            float magnitude=ch.Vel.Length();
            float adjust=MathF.Abs(normal.Y)<.000001f?0f:ch.Vel.X*-normal.X/normal.Y;
            ch.Vel.Y-=adjust;ch.Vel.Y=MathF.Abs(ch.Vel.Y)*creature.Bounce;
            if(ch.Vel.Y<creature.Gravity||ch.Vel.Y<1f+9f*(1f-creature.Bounce))ch.Vel.Y=0;
            ch.Vel.Y+=adjust;ch.Vel.X*=Math.Clamp(creature.SurfaceFriction*2f,0f,1f);
            float l=ch.Vel.Length();if(l>magnitude&&l>.000001f)ch.Vel*=magnitude/l;
        }
    }

    internal static Vector2 ApplyDepth(Vector2 v,Vector2 depthPoint,float depth)
    {
        depth*=-.025f;v-=depthPoint;depth=(10-depth)*.1f;v/=depth;v+=depthPoint;return v;
    }

    private static float SampleHandle((Vector2 l,Vector2 m,Vector2 r,float ht) left,(Vector2 l,Vector2 m,Vector2 r,float ht) right,float x)
    {
        if(x<left.m.X)return LerpUnclamped(left.m.Y,left.l.Y,InvLerpUnclamped(left.m.X,left.l.X,x));
        if(x>right.m.X)return LerpUnclamped(right.m.Y,right.r.Y,InvLerpUnclamped(right.m.X,right.r.X,x));
        float lo=0,hi=1;for(int i=0;i<16;i++){float t=(lo+hi)*.5f;if(Cubic(left.m.X,left.r.X,right.l.X,right.m.X,t)<x)lo=t;else hi=t;}
        return Cubic(left.m.Y,left.r.Y,right.l.Y,right.m.Y,(lo+hi)*.5f);
    }
    private static bool RotatedYAbove(Vector2 p,Vector2 center,Vector2 normal)
    {
        float deg=MathF.Atan2(normal.X,normal.Y)*180f/MathF.PI;Vector2 v=p-center;float r=-deg*MathF.PI/180f,cs=MathF.Cos(r),sn=MathF.Sin(r);float y=v.X*sn+v.Y*cs;return y>0;
    }
    private static float Cubic(float a,float b,float c,float d,float t){float u=1-t;return u*u*u*a+3*u*u*t*b+3*u*t*t*c+t*t*t*d;}
    private static string[] ParseTokens(string raw)=>(raw??"").Split('~');
    private static float Parse(string[] a,int i,float d=0)=>i>=0&&i<a.Length&&float.TryParse(a[i],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;
    private static bool TryVec(string s,out Vector2 v){v=Vector2.Zero;var q=(s??"").Split('^');if(q.Length<2)return false;v=new(Parse(q,0),Parse(q,1));return true;}
    private static string F(float v)=>v.ToString(CultureInfo.InvariantCulture);
    private static Vector2 DegVec(float deg){float r=deg*MathF.PI/180;return new(MathF.Sin(r),MathF.Cos(r));}
    private static Vector2 SafeNorm(Vector2 v)=>v.LengthSquared()>.0000001f?Vector2.Normalize(v):Vector2.Zero;
    private static Vector2 Perp(Vector2 v)=>new(-v.Y,v.X);
    private static float Normalize(float f,float d)=>float.IsNaN(f)||float.IsInfinity(f)?d:f;
    private static float InvLerp(float a,float b,float x)=>MathF.Abs(b-a)<.000001f?0:Math.Clamp((x-a)/(b-a),0,1);
    private static float InvLerpUnclamped(float a,float b,float x)=>MathF.Abs(b-a)<.000001f?0:(x-a)/(b-a);
    private static float Lerp(float a,float b,float t)=>a+(b-a)*t;
    private static float LerpUnclamped(float a,float b,float t)=>a+(b-a)*t;
}
