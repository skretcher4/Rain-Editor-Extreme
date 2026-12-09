using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class GPWatcherToyState
    {
        public Vector2 Pos,Last,Vel,Pos2,Last2,Vel2,SourcePos;
        public float Rot,LastRot,Spin,Unstable;
        public double LastTime=-1,Carry;
        public uint Rng=1;
        public Vector2[] Heads=Array.Empty<Vector2>();
        public Vector2[] HeadOff=Array.Empty<Vector2>();
        public Vector2[] Nails=Array.Empty<Vector2>();
        public Vector2[] NailVar=Array.Empty<Vector2>();
    }
    private sealed class GPEyeState { public float Eye,LastEye; public Vector2 Dir,LastDir,Look; public double Last=-1; public uint Rng=1; }
    private sealed class GPZapperState
    {
        public float Temp,Cooling,LastTemp,LastCooling,Carry,Disturbance;
        public int ShortTicks;
        public double Last=-1;
        public uint Rng=1;
    }
    private sealed class GPClawState { public Vector2[] Joint=new Vector2[4]; public float[] Ang=new float[3],LastAng=new float[3],AngVel=new float[3]; public Vector2 Target,BaseDir; public double Last=-1; public float Carry; public uint Rng=1; }
    private sealed class GPReaderSlideElement
    {
        public string Kind="",Name="",Shader="PearlReaderContent"; public string[] Modifiers=Array.Empty<string>();
        public float AtlasW=1f,AtlasH=1f,AtlasFrames=1f;
        public int TextNx=1,TextNy=1,TextFont; public float TextSeed;
    }
    private sealed class GPReaderContentInfo
    {
        public Vector2 RawSize=new(100,100),Size=new(100,100); public int Frames=100; public float RelativeTime=1f,FadeTime=20f,GlobalScale=1f;
        public bool DebugMode,Opaque,NoGlow; public string Shader="PearlReaderProjection",FilePath="";
        public float RandomOffset,RandomOffset2;
        public readonly List<GPReaderSlideElement> Elements=new();
    }
    private sealed class GPPearlReaderState
    {
        public Vector2 ClawPos,LastClawPos,TargetPos,LastTargetPos,TargetDir,LastTargetDir,PickupFrom;
        public Vector2[] RayPos=new Vector2[20],LastRayPos=new Vector2[20];
        public IntegratedDevToolsState.ObjectInstance TargetPearl;
        public int Action,Delay=40,HaltPearl,Arm,ArmMax=20,ProjectLife,ProjectMax=200,CalibrationMax=100,ContentMax=100,Signature;
        public bool ArmCountsUp=true,HasPickup,ProjectionInProgress,MovedPearl,ContentLoaded,StatusInitialized;
        public float ClawClosed,LastClawClosed,Distance,RayFade,ProgressBar,LastProgressBar,LastArmExtended;
        public Vector2 CalibrationSize=new(100,100),ContentSize=new(100,100),ProjectionSize=Vector2.Zero; public Vector4 StatusColor=Vector4.Zero;
        public GPReaderContentInfo CalibrationInfo,ContentInfo,ActiveInfo;
        public double Last=-1; public float Carry; public uint Rng=1;
    }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPWatcherToyState> gpWatcherToys=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPEyeState> gpDaemonEyes=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPZapperState> gpZappers=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPClawState> gpDaemonClaws=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPPearlReaderState> gpPearlReaders=new();
    private readonly HashSet<string> gpPearlReaderPendingAssets=new(StringComparer.OrdinalIgnoreCase);

    private static bool IsGameplayWatcherPass2Type(string t)
    {
        if(string.IsNullOrEmpty(t))return false;
        return t.Equals("PrinceBulb",StringComparison.OrdinalIgnoreCase)||t.Equals("SpinToy",StringComparison.OrdinalIgnoreCase)||t.Equals("BallToy",StringComparison.OrdinalIgnoreCase)||t.Equals("SoftToy",StringComparison.OrdinalIgnoreCase)||t.Equals("WeirdToy",StringComparison.OrdinalIgnoreCase)||t.StartsWith("ARZapper",StringComparison.OrdinalIgnoreCase)||t.Equals("DaemonClaw",StringComparison.OrdinalIgnoreCase)||t.Equals("DaemonEye",StringComparison.OrdinalIgnoreCase)||t.Equals("DaemonCrown",StringComparison.OrdinalIgnoreCase)||t.Equals("PearlReader",StringComparison.OrdinalIgnoreCase);
    }

    private GPWatcherToyState GPGetWatcherToy(IntegratedDevToolsState.ObjectInstance o,string type)
    {
        if(gpWatcherToys.TryGetValue(o,out var s))
        {
            // PlacedObject.pos is the spawn point. Editing/moving a Toy in DevTools must
            // recreate its PhysicalObject state at the new authored position instead of
            // leaving the cached preview body behind at the old coordinates.
            if(Vector2.DistanceSquared(s.SourcePos,o.Pos)<0.01f)return s;
            gpWatcherToys.Remove(o);
        }
        uint r=(uint)Math.Max(1,HashCode.Combine(type,o.Pos.X,o.Pos.Y));
        s=new GPWatcherToyState{Pos=o.Pos,Last=o.Pos,Pos2=o.Pos+new Vector2(14,0),Last2=o.Pos+new Vector2(14,0),SourcePos=o.Pos,Rng=r};
        if(type.Equals("SoftToy",StringComparison.OrdinalIgnoreCase))
        {
            s.Heads=new Vector2[5];s.HeadOff=new Vector2[5];float target=57.5f;
            for(int i=0;i<5;i++){float n=MathF.Ceiling(i/2f);if(i%2==0)n*=-1;float a=(n*30f)*MathF.PI/180f;Vector2 v=new(-MathF.Sin(a)*target,MathF.Cos(a)*target);float aa=GP01(ref r)*MathF.PI*2,rr=GP01(ref r)*target*.25f;v+=new Vector2(MathF.Cos(aa),MathF.Sin(aa))*rr;if(v.Length()>target)v=Vector2.Normalize(v)*target;s.HeadOff[i]=v;s.Heads[i]=o.Pos+v;}
        }
        if(type.Equals("WeirdToy",StringComparison.OrdinalIgnoreCase))
        {
            int n=GPRangeInt(ref r,7,13);s.Nails=new Vector2[n];s.NailVar=new Vector2[n];
            for(int i=0;i<n;i++){float a=GP01(ref r)*MathF.PI*2,rr=Lerp(.3f,.7f,GP01(ref r));s.Nails[i]=new Vector2(MathF.Cos(a),MathF.Sin(a))*rr;s.NailVar[i]=new Vector2(GP01(ref r),GP01(ref r));}
            Array.Sort(s.Nails,(a,b)=>b.Y.CompareTo(a.Y));
        }
        gpWatcherToys[o]=s;return s;
    }

    private static void GPResolveToySlope(LevelDocument doc,ref Vector2 p,Vector2 previous,ref Vector2 v,float rad,float bounce,float friction)
    {
        const float tile=20f;
        int tx=(int)MathF.Floor(p.X/tile),ty=(int)MathF.Floor(p.Y/tile);
        for(int ox=-1;ox<=1;ox++)for(int oy=-1;oy<=1;oy++)
        {
            int x=tx+ox,y=ty+oy;if(!RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y))continue;
            int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y);if(t<2||t>5)continue;
            Vector2 mid=new((x+.5f)*tile,(y+.5f)*tile);if(MathF.Abs(p.X-mid.X)>10f+rad)continue;
            float lx=Math.Clamp(p.X-(mid.X-10f),0f,20f);
            float surface=(t==2||t==5)?mid.Y-10f+lx:mid.Y+10f-lx;
            bool floorFacing=t==2||t==3;
            if(floorFacing&&p.Y-rad<surface&&previous.Y-rad>=surface-.5f)
            {p.Y=surface+rad+.01f;if(v.Y<0)v.Y=MathF.Abs(v.Y)*bounce;v.X*=friction;}
            else if(!floorFacing&&p.Y+rad>surface&&previous.Y+rad<=surface+.5f)
            {p.Y=surface-rad-.01f;if(v.Y>0)v.Y=-MathF.Abs(v.Y)*bounce;}
        }
    }

    private static void GPResolveToyHorizontal(LevelDocument doc,ref Vector2 p,float previousX,ref Vector2 v,float rad,float bounce)
    {
        const float tile=20f;
        if(v.X>0f)
        {
            int tx=(int)MathF.Floor((p.X+rad)/tile),ty=(int)MathF.Floor(p.Y/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,false)){float edge=tx*tile-rad-.01f;if(previousX<=edge+rad){p.X=edge;v.X=-MathF.Abs(v.X)*bounce;}}
        }
        else if(v.X<0f)
        {
            int tx=(int)MathF.Floor((p.X-rad)/tile),ty=(int)MathF.Floor(p.Y/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,false)){float edge=(tx+1)*tile+rad+.01f;if(previousX>=edge-rad){p.X=edge;v.X=MathF.Abs(v.X)*bounce;}}
        }
    }

    private static void GPResolveToyVertical(LevelDocument doc,ref Vector2 p,float previousY,ref Vector2 v,float rad,float bounce,float friction)
    {
        const float tile=20f;
        if(v.Y<=0f)
        {
            int tx=(int)MathF.Floor(p.X/tile),ty=(int)MathF.Floor((p.Y-rad)/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,true))
            {
                float edge=(ty+1)*tile+rad+.01f;
                if(previousY>=edge-rad){p.Y=edge;if(v.Y<0)v.Y=MathF.Abs(v.Y)*bounce;v.X*=friction;}
            }
        }
        if(v.Y>0f)
        {
            int tx=(int)MathF.Floor(p.X/tile),ty=(int)MathF.Floor((p.Y+rad)/tile);
            if(SwarmerCardinalSolid(doc,tx,ty,false))
            {
                float edge=ty*tile-rad-.01f;
                if(previousY<=edge+rad){p.Y=edge;v.Y=-MathF.Abs(v.Y)*bounce;}
            }
        }
    }

    private void GPStepToy(LevelDocument doc,GPWatcherToyState s,float rad,float gravity,float bounce,float friction,bool two=false)
    {
        void Step(ref Vector2 p,ref Vector2 last,ref Vector2 v,float rr)
        {
            last=p;v.Y-=gravity*.9f;v*=.999f;
            // The old preview only tested the body's CENTER after moving. Toys have radii up to
            // 26px, so they could visibly sink through a 20px floor (or tunnel across it).
            // Resolve the BodyChunk-sized boundary in small axis steps, including one-way floors
            // and the four vanilla slope orientations.
            Vector2 motion=v;int sub=Math.Clamp((int)MathF.Ceiling(Math.Max(MathF.Abs(motion.X),MathF.Abs(motion.Y))/2f),1,32);
            Vector2 step=motion/sub;
            for(int i=0;i<sub;i++)
            {
                Vector2 prev=p;p.X+=step.X;GPResolveToyHorizontal(doc,ref p,prev.X,ref v,rr,bounce);
                prev=p;p.Y+=step.Y;GPResolveToyVertical(doc,ref p,prev.Y,ref v,rr,bounce,friction);GPResolveToySlope(doc,ref p,prev,ref v,rr,bounce,friction);
            }
            float w=RainWorldRoomSpace.RuntimeWidth(doc)*20f,h=RainWorldRoomSpace.RuntimeHeight(doc)*20f;
            if(p.X<rr){p.X=rr;if(v.X<0)v.X=-v.X*bounce;}if(p.X>w-rr){p.X=Math.Max(rr,w-rr);if(v.X>0)v.X=-v.X*bounce;}
            if(p.Y<rr){p.Y=rr;if(v.Y<0)v.Y=-v.Y*bounce;}if(p.Y>h-rr){p.Y=Math.Max(rr,h-rr);if(v.Y>0)v.Y=-v.Y*bounce;}
        }
        Step(ref s.Pos,ref s.Last,ref s.Vel,rad);
        if(two){Step(ref s.Pos2,ref s.Last2,ref s.Vel2,rad);float d=Vector2.Distance(s.Pos,s.Pos2),min=rad*.6f,max=rad*1.5f;if(d>.001f){Vector2 n=(s.Pos2-s.Pos)/d;float target=Math.Clamp(d,min,max);float delta=d-target;s.Pos+=n*delta*.5f;s.Pos2-=n*delta*.5f;}}
    }

    private static Vector2 GPBezier(Vector2 A,Vector2 cA,Vector2 B,Vector2 cB,float f)
    {
        Vector2 mid=Vector2.Lerp(cA,cB,f);cA=Vector2.Lerp(A,cA,f);cB=Vector2.Lerp(cB,B,f);cA=Vector2.Lerp(cA,mid,f);cB=Vector2.Lerp(mid,cB,f);return Vector2.Lerp(cA,cB,f);
    }
    private static Vector2 GPBezierDerivative(Vector2 A,Vector2 cA,Vector2 B,Vector2 cB,float f)
    {
        float q=1f-f;return 3f*q*q*(cA-A)+6f*q*f*(cB-cA)+3f*f*f*(B-cB);
    }
    private static Vector2 GPReaderBase(Vector2 placed)=>new(MathF.Floor(placed.X/20f)*20f+10f,MathF.Floor(placed.Y/20f)*20f+10f);
    private static void GPTickCounter(ref int value,int max,bool up){if(up){if(value<max)value++;}else if(value>0)value--;}
    private static bool GPCounterFinished(int value,int max,bool up)=>up?value>=max:value<=0;

    private GPPearlReaderState GPGetPearlReader(IntegratedDevToolsState.ObjectInstance o)
    {
        Vector2 projection=o.HasPrimaryHandle?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",0),FieldFloat(o,"handlePos.y",100));
        int sig=HashCode.Combine(o.Pos.X,o.Pos.Y,projection.X,projection.Y);
        if(gpPearlReaders.TryGetValue(o,out var s)&&s.Signature==sig)return s;
        Vector2 b=GPReaderBase(o.Pos),dock=b+Vector2.UnitY*25f;
        s=new GPPearlReaderState{Signature=sig,ClawPos=dock,LastClawPos=dock,TargetPos=dock,LastTargetPos=dock,TargetDir=Vector2.UnitY*100f,LastTargetDir=Vector2.UnitY*100f,Rng=(uint)Math.Max(1,HashCode.Combine(sig,0x50EA1))};
        for(int i=0;i<s.RayPos.Length;i++)s.RayPos[i]=s.LastRayPos[i]=b+projection;
        gpPearlReaders[o]=s;return s;
    }

    private void GPReaderReset(GPPearlReaderState s,Vector2 basep)
    {
        Vector2 dock=basep+Vector2.UnitY*25f;s.Delay=40;s.ClawPos=dock;s.LastClawPos=dock;s.HaltPearl=0;s.TargetPearl=null;s.HasPickup=false;s.ContentLoaded=false;s.ProjectLife=0;s.ProjectionInProgress=false;s.RayFade=0;s.ProgressBar=s.LastProgressBar=0;s.ClawClosed=s.LastClawClosed=0;s.Arm=0;s.ArmMax=Math.Max(1,s.ArmMax);s.ArmCountsUp=true;
    }

    private void GPReaderFindStorage(LevelDocument doc,GPPearlReaderState s,Vector2 basep)
    {
        if(s.HasPickup){s.TargetPos=s.PickupFrom;s.TargetDir=Vector2.UnitY*100f;return;}
        s.TargetPos=basep;s.TargetDir=Vector2.UnitY*100f;
        int bx=(int)MathF.Floor(basep.X/20f),by=(int)MathF.Floor(basep.Y/20f);
        // Source asks AIMap fallRiskTile for ten RandomPoint() samples inside IntRect(-6,-1,4,5).
        // RandomPoint uses integer Random.Range with an exclusive upper bound => x[-6..3], y[-1..4].
        // RVE has no prebuilt AIMap, so reconstruct the useful part of fallRiskTile by following the
        // sampled empty column downward to its first floor landing and only accept it when that landing
        // remains inside the same storageArea, then use MiddleOfTile(fallRiskTile)+down*10 exactly.
        for(int k=0;k<10;k++)
        {
            int ox=GPRangeInt(ref s.Rng,-6,4),oy=GPRangeInt(ref s.Rng,-1,5),tx=bx+ox,ty=by+oy;
            if(RainWorldGameplayPlacedObjects.Solid(doc,tx,ty))continue;int landY=ty;
            while(landY>0&&!RainWorldGameplayPlacedObjects.Solid(doc,tx,landY-1))landY--;
            int relX=tx-bx,relY=landY-by;if(relX < -6||relX > 4||relY < -1||relY > 5)continue;
            s.TargetPos=new Vector2(tx*20f+10f,landY*20f);break;
        }
    }

    private void GPReaderSetAction(LevelDocument doc,GPPearlReaderState s,int action,Vector2 basep)
    {
        // PearlReader.SetAction starts by restoring pearl terrain collision. Mirror that ownership
        // boundary for the standalone consumable solver; MovePearl will set Captured again on the
        // actions that physically hold the pearl in the claw.
        if(s.TargetPearl!=null&&consumableStates.TryGetValue(s.TargetPearl,out var existingPearl))existingPearl.Captured=false;
        if(action==1||action==6)s.ArmCountsUp=true;
        if(action==3)s.ArmCountsUp=false;
        if(action==2){s.ArmMax=40;s.Arm=40;}
        if(action==6)GPReaderFindStorage(doc,s,basep);
        if(action==0)GPReaderReset(s,basep);
        s.Action=action;
    }
    private void GPReaderNextAction(LevelDocument doc,GPPearlReaderState s,Vector2 basep)
    {
        if(s.Action==0)GPReaderSetAction(doc,s,1,basep);
        else if(s.Action==1)GPReaderSetAction(doc,s,2,basep);
        else if(s.Action==2)GPReaderSetAction(doc,s,3,basep);
        else if(s.Action==3)GPReaderSetAction(doc,s,s.TargetPearl!=null?4:0,basep);
        else if(s.Action==4)GPReaderSetAction(doc,s,5,basep);
        else if(s.Action==5)GPReaderSetAction(doc,s,6,basep);
        else if(s.Action==6)GPReaderSetAction(doc,s,3,basep);
        else GPReaderSetAction(doc,s,0,basep);
    }

    private bool GPReaderTryAcquirePearl(LevelDocument doc,IntegratedDevToolsState state,GPPearlReaderState s,Vector2 basep,double now)
    {
        IntegratedDevToolsState.ObjectInstance ground=null;ConsumableRuntimeState groundSt=null;float groundDist=float.MaxValue;
        foreach(var q in state.Objects)
        {
            if(q==null||(!q.Type.Equals("DataPearl",StringComparison.OrdinalIgnoreCase)&&!q.Type.Equals("UniqueDataPearl",StringComparison.OrdinalIgnoreCase)))continue;
            if(!RainWorldGameplayPlacedObjects.ObjectActiveStandalone(state,q))continue;
            var ps=GetConsumableState(doc,q,now);float dist=Vector2.Distance(ps.Pos,basep),speed=ps.Vel.Length();
            if(dist<=400f&&speed>=5f)
            {
                s.TargetPearl=q;s.HasPickup=false;s.ArmMax=Math.Max(10,(int)((dist-speed)/30f));s.Arm=Math.Clamp(s.Arm,0,s.ArmMax);return true;
            }
            // PearlPutOnGround relies on SocialEventRecognizer. RVE has no ownership-age event stream,
            // so only use a settled-on-floor pearl as the editor equivalent of that source path.
            if(dist<=200f&&speed<5f)
            {
                int tx=(int)MathF.Floor(ps.Pos.X/20f),ty=(int)MathF.Floor((ps.Pos.Y-6f)/20f);
                if(RainWorldGameplayPlacedObjects.Solid(doc,tx,ty)&&dist<groundDist){ground=q;groundSt=ps;groundDist=dist;}
            }
        }
        if(ground!=null)
        {
            s.TargetPearl=ground;s.HasPickup=true;s.PickupFrom=groundSt.Pos;s.Delay=40;s.ArmMax=40;s.Arm=Math.Clamp(s.Arm,0,s.ArmMax);return true;
        }
        return false;
    }

    private ConsumableRuntimeState GPReaderTargetState(LevelDocument doc,GPPearlReaderState s,double now)
    {
        if(s.TargetPearl==null)return null;
        if(!consumableStates.ContainsKey(s.TargetPearl))return GetConsumableState(doc,s.TargetPearl,now);
        return consumableStates[s.TargetPearl];
    }

    private void GPReaderMoveClaw(GPPearlReaderState s,Vector2 basep)
    {
        float f=s.ArmMax<=0?0f:Math.Clamp(s.Arm/(float)s.ArmMax,0f,1f);Vector2 dock=basep+Vector2.UnitY*25f,ctrl=basep+Vector2.UnitY*100f;s.ClawPos=GPBezier(dock,ctrl,s.TargetPos,s.TargetPos+s.TargetDir,f);s.Distance=Vector2.Distance(basep,s.TargetPos)/400f;
    }
    private void GPReaderMovePearl(LevelDocument doc,GPPearlReaderState s,double now)
    {
        var ps=GPReaderTargetState(doc,s,now);if(ps==null)return;s.MovedPearl=true;ps.Captured=true;ps.LastPos=ps.Pos;ps.Pos=s.ClawPos;ps.Vel=Vector2.UnitY;
    }
    private void GPReaderSetTargetToPearl(LevelDocument doc,GPPearlReaderState s,double now,bool direction)
    {
        var ps=GPReaderTargetState(doc,s,now);if(ps==null)return;s.TargetPos=ps.Pos+ps.Vel;if(direction)s.TargetDir=s.HasPickup?Vector2.UnitY*100f:ps.Vel*7f;
    }

    private static float[] GPReaderFloats(string data)
    {
        if(string.IsNullOrWhiteSpace(data))return Array.Empty<float>();string[] a=data.Split(',',StringSplitOptions.RemoveEmptyEntries);var v=new List<float>(a.Length);foreach(string x in a)if(float.TryParse(x.Trim(),NumberStyles.Any,CultureInfo.InvariantCulture,out float f))v.Add(f);return v.ToArray();
    }
    private static float GPReaderMod(float x,float m){if(MathF.Abs(m)<1e-7f)return 0f;float r=x%m;return r<0?r+m:r;}
    private static float GPReaderILerp(float start,float end,float t,int ease)
    {
        float p=MathF.Abs(end-start)<1e-7f?(t>=end?1f:0f):Math.Clamp((t-start)/(end-start),0f,1f);if(ease==1)p*=p;else if(ease==2)p=1f-(1f-p)*(1f-p);else if(ease==3)p=.5f-MathF.Cos(p*MathF.PI)*.5f;return p;
    }
    private static float GPReaderHash01(int seed,int salt)
    {
        uint x=unchecked((uint)seed*747796405u+(uint)salt*2891336453u);x^=x>>16;x*=2246822519u;x^=x>>13;x*=3266489917u;x^=x>>16;return (x&0x00FFFFFF)/16777215f;
    }
    private static Vector3 GPReaderRgbToHsv(Vector4 c)
    {
        float max=Math.Max(c.X,Math.Max(c.Y,c.Z)),min=Math.Min(c.X,Math.Min(c.Y,c.Z)),d=max-min,h=0f;
        if(d>1e-7f){if(max==c.X)h=GPReaderMod((c.Y-c.Z)/d,6f);else if(max==c.Y)h=(c.Z-c.X)/d+2f;else h=(c.X-c.Y)/d+4f;h/=6f;}
        return new Vector3(h,max<=1e-7f?0f:d/max,max);
    }
    private static Vector4 GPReaderHsvToRgb(float h,float sat,float val,float alpha=1f)
    {
        h=GPReaderMod(h,1f)*6f;int i=(int)MathF.Floor(h);float f=h-i,p=val*(1-sat),q=val*(1-sat*f),t=val*(1-sat*(1-f));
        Vector3 c=(i%6) switch{0=>new Vector3(val,t,p),1=>new Vector3(q,val,p),2=>new Vector3(p,val,t),3=>new Vector3(p,q,val),4=>new Vector3(t,p,val),_=>new Vector3(val,p,q)};return new Vector4(c,alpha);
    }
    private static float GPReaderAnimatePerlin(float time)=>FlamePerlin(time);

    private bool GPReaderTryLoadContentInfo(string name,int seed,out GPReaderContentInfo info)
    {
        info=new GPReaderContentInfo();if(string.IsNullOrWhiteSpace(preparedAssetsRoot)||string.IsNullOrWhiteSpace(name))return false;
        string low=name.ToLowerInvariant(),root=preparedAssetsRoot;var candidates=new List<string>();
        void Add(string x){if(!string.IsNullOrWhiteSpace(x)&&!candidates.Contains(x,StringComparer.OrdinalIgnoreCase))candidates.Add(x);}
        Add(Path.Combine(root,"mergedmods","pearls",low+".txt"));Add(Path.Combine(root,"pearls",low+".txt"));
        Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","mergedmods","pearls",low+".txt"));Add(Path.Combine(root,"RainWorld_Data","StreamingAssets","pearls",low+".txt"));
        string[] dirs={Path.Combine(root,"mergedmods","pearls",low),Path.Combine(root,"pearls",low),Path.Combine(root,"RainWorld_Data","StreamingAssets","mergedmods","pearls",low),Path.Combine(root,"RainWorld_Data","StreamingAssets","pearls",low)};
        foreach(string d in dirs)
        {
            try
            {
                if(!Directory.Exists(d))continue;var arr=Directory.GetFiles(d,"*.txt");Array.Sort(arr,StringComparer.OrdinalIgnoreCase);if(arr.Length>0){int idx=(int)MathF.Floor(GPReaderHash01(seed,0x5151)*arr.Length);idx=Math.Clamp(idx,0,arr.Length-1);Add(arr[idx]);}
            }
            catch{}
        }
        foreach(string file in candidates)
        {
            try
            {
                if(!File.Exists(file))continue;string txt=File.ReadAllText(file);string[] sections=txt.Split(new[]{"\r\n|\r\n","\r|\r","\n|\n"},StringSplitOptions.RemoveEmptyEntries);if(sections.Length==0)continue;
                for(int si=0;si<sections.Length;si++)sections[si]=string.Join("",sections[si].Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries));
                float[] head=GPReaderFloats(sections[0]);float w=head.Length>0?head[0]:100f,h=head.Length>1?head[1]:100f,total=head.Length>2?head[2]:100f,rel=head.Length>3?head[3]:1f;
                info.RawSize=new Vector2(w,h);info.Frames=Math.Max(1,(int)total);info.RelativeTime=rel;info.FadeTime=20f;info.GlobalScale=1f;info.FilePath=file;info.RandomOffset=GPReaderHash01(seed,17);info.RandomOffset2=GPReaderHash01(seed,31);
                for(int si=1;si<sections.Length;si++)
                {
                    string[] lines=sections[si].Split(new[]{"\r\n","\r","\n"},StringSplitOptions.RemoveEmptyEntries);if(lines.Length==0)continue;string first=lines[0].Trim();int colon=first.IndexOf(':');string key=(colon<0?first:first[..colon]).Trim().ToLowerInvariant(),data=colon<0?"":first[(colon+1)..].Trim();
                    if(key=="globalscale"){float[] f=GPReaderFloats(data);info.GlobalScale=f.Length>0?f[0]:1f;continue;}
                    if(key=="fadetime"){float[] f=GPReaderFloats(data);if(f.Length>0)info.FadeTime=Math.Clamp(f[0]*40f,1f,info.Frames*.5f);continue;}
                    if(key=="debug"||key=="dbg"){info.DebugMode=true;info.Shader="PearlReaderProjectionDebug";continue;}
                    if(key=="noglow"){info.DebugMode=true;info.NoGlow=true;continue;}
                    if(key=="opaque"){info.Opaque=true;info.Shader="PearlReaderProjectionOpaque";continue;}
                    if(key=="shader"&&!string.IsNullOrWhiteSpace(data)){info.Shader=data;continue;}
                    if(key=="container"||key=="holdpoint"||key=="hold"||key=="sound"||key=="snd"||key=="dialog"||key=="conversation"||key=="convo")continue;
                    if(key=="image"||key=="img"||key=="atlas")
                    {
                        string[] props=data.Split(',',StringSplitOptions.RemoveEmptyEntries);if(props.Length==0)continue;var mods=lines.Length>1?lines[1..]:Array.Empty<string>();var el=new GPReaderSlideElement{Kind=key,Name=props[0].Trim(),Modifiers=mods};
                        if(key=="atlas")
                        {
                            if(props.Length>1&&float.TryParse(props[1],NumberStyles.Any,CultureInfo.InvariantCulture,out float fw))el.AtlasW=Math.Max(1,fw);
                            if(props.Length>2&&float.TryParse(props[2],NumberStyles.Any,CultureInfo.InvariantCulture,out float fh))el.AtlasH=Math.Max(1,fh);
                            if(props.Length>3&&float.TryParse(props[3],NumberStyles.Any,CultureInfo.InvariantCulture,out float nf))el.AtlasFrames=Math.Max(1,nf);
                        }
                        foreach(string mod in mods){int mc=mod.IndexOf(':');if(mc>0&&mod[..mc].Equals("shader",StringComparison.OrdinalIgnoreCase)&&mc+1<mod.Length)el.Shader=mod[(mc+1)..].Trim();}
                        info.Elements.Add(el);
                    }
                    else if(key=="text"||key=="txt")
                    {
                        // PearlContent.Text renders a grid cut from the real `glyphs` atlas. Keep the
                        // exact nx/ny/font/seed contract and the normal modifier chain.
                        float[] f=GPReaderFloats(data);if(f.Length<2)continue;var el=new GPReaderSlideElement{Kind="text",Name="glyphs",Modifiers=lines.Length>1?lines[1..]:Array.Empty<string>(),TextNx=Math.Max(1,(int)f[0]),TextNy=Math.Max(1,(int)f[1]),TextFont=f.Length>2?(int)f[2]:0,TextSeed=f.Length>3?f[3]:0f};info.Elements.Add(el);
                    }
                    else if(key=="soundvisual"||key=="sndvis")
                    {
                        // Vanilla's SoundVisual uses the listDivider texture and a 31-segment audio spectrum mesh.
                        // The standalone editor has no Rain World AudioSource, but preserve the visual element slot
                        // and modifiers so the projection layout does not collapse.
                        info.Elements.Add(new GPReaderSlideElement{Kind="soundvisual",Name="listDivider",Modifiers=lines.Length>1?lines[1..]:Array.Empty<string>()});
                    }
                }
                info.Size=info.RawSize*info.GlobalScale;return true;
            }
            catch{}
        }
        return false;
    }

    private void GPReaderPrepareContent(GPPearlReaderState s)
    {
        int seed=s.TargetPearl!=null?HashCode.Combine(s.TargetPearl.Pos.X,s.TargetPearl.Pos.Y,FieldString(s.TargetPearl,"pearlType","Misc")):s.Signature;
        // Source loads calibration_sequence with seed 0. It later only assigns calibrationSequence.seed,
        // which does NOT regenerate randomOffset/randomOffset2 or directory selection.
        if(!GPReaderTryLoadContentInfo("calibration_sequence",0,out var cal))cal=new GPReaderContentInfo();
        string pearlName=s.TargetPearl!=null?FieldString(s.TargetPearl,"pearlType","Misc").ToLowerInvariant():"misc";
        if(!GPReaderTryLoadContentInfo(pearlName,seed,out var content)&&!GPReaderTryLoadContentInfo("misc",seed,out content))content=new GPReaderContentInfo();
        s.CalibrationInfo=cal;s.ContentInfo=content;s.ActiveInfo=cal;s.CalibrationSize=cal.Size;s.ContentSize=content.Size;s.CalibrationMax=Math.Max(1,cal.Frames);s.ContentMax=Math.Max(1,content.Frames);s.ProjectMax=s.CalibrationMax+s.ContentMax;s.ProjectionSize=Vector2.Zero;
        // Do NOT allocate atlas textures from inside the active command list. Queue the exact pearlsslides
        // elements; PrepareAssets() consumes this set before the next frame's CommandList.Begin().
        foreach(var e in cal.Elements)if(!string.IsNullOrWhiteSpace(e.Name))gpPearlReaderPendingAssets.Add(e.Name);
        foreach(var e in content.Elements)if(!string.IsNullOrWhiteSpace(e.Name))gpPearlReaderPendingAssets.Add(e.Name);
    }

    private static void GPReaderEvalElement(GPReaderSlideElement el,GPReaderContentInfo info,float phase01,int frameCount,out Vector2 pos,out Vector2 size,out float rotation,out Vector4 color,out float level,out bool keepAspect,out float animationFrame)
    {
        pos=Vector2.Zero;size=Vector2.One;rotation=0f;color=Vector4.One;level=1f;keepAspect=true;animationFrame=MathF.Floor(frameCount/3.33333325f);float p=phase01*info.RelativeTime,localTime=p;bool useLocal=false;float randomOffset=info.RandomOffset;
        foreach(string raw in el.Modifiers)
        {
            string line=(raw??"").Trim();if(line.Length==0)continue;int c=line.IndexOf(':');string key=(c<0?line:line[..c]).Trim().ToLowerInvariant(),data=c<0?"":line[(c+1)..];if(key=="shader")continue;float[] f=GPReaderFloats(data);float q=useLocal?localTime:p;
            if(key=="rect"&&f.Length>=2)
            {
                keepAspect=false;Vector2 bl=new(f[0],f[1]),tr=f.Length>3?new Vector2(f[2],f[3]):new Vector2(1-f[0],1-f[1]);float st=f.Length>4?f[4]:0,en=f.Length>5?f[5]:(f.Length>4?f[4]+.0001f:0);int ease=f.Length>6?(int)f[6]:0;Vector2 bp=(tr+bl-Vector2.One)*.5f,bs=tr-bl;if(st==0&&en==0){pos=bp;size=bs;}else{float z=GPReaderILerp(st,en,q,ease);pos=Vector2.Lerp(pos,bp,z);size=Vector2.Lerp(size,bs,z);}continue;
            }
            if(key=="fit"&&f.Length>=2)
            {
                keepAspect=false;Vector2 bl=new(f[0],f[1]),tr=f.Length>3?new Vector2(f[2],f[3]):new Vector2(1-f[0],1-f[1]);if(tr.X==bl.X)tr.X+=1e-5f;if(tr.Y==bl.Y)tr.Y+=1e-5f;Vector2 inv=Vector2.One/(tr-bl),bp=(Vector2.One-tr-bl)*.5f*inv;float st=f.Length>4?f[4]:0,en=f.Length>5?f[5]:(f.Length>4?f[4]+.0001f:0);int ease=f.Length>6?(int)f[6]:0;if(st==0&&en==0){pos=bp;size=inv;}else{float z=GPReaderILerp(st,en,q,ease);pos=Vector2.Lerp(pos,bp,z);size=Vector2.Lerp(size,inv,z);}continue;
            }
            if((key=="move"||key=="pos")&&f.Length>=2){float st=f.Length>2?f[2]:0,en=f.Length>3?f[3]:(f.Length>2?f[2]+.0001f:0);int ease=f.Length>4?(int)f[4]:0;Vector2 v=new(f[0],f[1]);pos+=st==0&&en==0?v:v*GPReaderILerp(st,en,q,ease);continue;}
            if((key=="size"||key=="scale")&&f.Length>=1){Vector2 v=new(f[0],f.Length>1?f[1]:f[0]);float st=f.Length>2?f[2]:0,en=f.Length>3?f[3]:(f.Length>2?f[2]+.0001f:0);int ease=f.Length>4?(int)f[4]:0;size=st==0&&en==0?v:Vector2.Lerp(size,v,GPReaderILerp(st,en,q,ease));continue;}
            if((key=="level"||key=="vol"||key=="volume"||key=="alpha")&&f.Length>=1){float st=f.Length>1?f[1]:0,en=f.Length>2?f[2]:(f.Length>1?f[1]+.0001f:0);int ease=f.Length>6?(int)f[6]:0;level=st==0&&en==0?f[0]:Lerp(level,f[0],GPReaderILerp(st,en,q,ease));continue;}
            if(key=="fadein"&&f.Length>=2){level*=GPReaderILerp(f[0],f[1],q,f.Length>2?(int)f[2]:0);continue;}
            if(key=="fadeout"&&f.Length>=2){level*=GPReaderILerp(f[1],f[0],q,f.Length>2?(int)f[2]:0);continue;}
            if((key=="rotate"||key=="rot")&&f.Length>=1){float st=f.Length>1?f[1]:0,en=f.Length>2?f[2]:(f.Length>1?f[1]+.0001f:0);int ease=f.Length>3?(int)f[3]:0;rotation+=st==0&&en==0?f[0]:f[0]*GPReaderILerp(st,en,q,ease);continue;}
            if(key=="spin"&&f.Length>=1){rotation+=frameCount*f[0];continue;}
            if(key=="blink"&&f.Length>=1){float mn=f.Length>1?f[1]:0;level*=Lerp(mn,1f,MathF.Sin(frameCount*.2f*f[0])*.5f+.5f);continue;}
            if(key=="rgb"&&f.Length>=3){float st=f.Length>3?f[3]:0,en=f.Length>4?f[4]:(f.Length>3?f[3]+.0001f:0);int ease=f.Length>5?(int)f[5]:0;float z=(st!=0||st!=en)?GPReaderILerp(st,en,q,ease):1f;color=Vector4.Lerp(color,new Vector4(f[0],f[1],f[2],1),z);continue;}
            if(key=="hsv"&&f.Length>=3){float st=f.Length>3?f[3]:0,en=f.Length>4?f[4]:(f.Length>3?f[3]+.0001f:0);int ease=f.Length>5?(int)f[5]:0;float z=(st!=0||st!=en)?GPReaderILerp(st,en,q,ease):1f;Vector3 hsv=GPReaderRgbToHsv(color);hsv=Vector3.Lerp(hsv,new Vector3(f[0],f[1],f[2]),z);color=GPReaderHsvToRgb(hsv.X,hsv.Y,hsv.Z,color.W);continue;}
            if((key=="rgbblink"||key=="blinkrgb")&&f.Length>=3){float mult=f.Length>3?f[3]:1f,z=MathF.Sin(frameCount*.2f*mult)*.5f+.5f;color=Vector4.Lerp(color,new Vector4(f[0],f[1],f[2],1),z);continue;}
            if((key=="hsvblink"||key=="blinkhsv")&&f.Length>=3){float mult=f.Length>3?f[3]:1f,z=MathF.Sin(frameCount*.2f*mult)*.5f+.5f;Vector3 hsv=GPReaderRgbToHsv(color);hsv=Vector3.Lerp(hsv,new Vector3(f[0],f[1],f[2]),z);color=GPReaderHsvToRgb(hsv.X,hsv.Y,hsv.Z,color.W);continue;}
            if((key=="osc"||key=="oscsize"||key=="oscscale"||key=="oscrot")&&f.Length>=2)
            {
                int mode=key=="osc"?0:key=="oscrot"?2:1;float speed=mode==0?(f.Length>4?f[4]:1f):(f.Length>2?f[2]:1f),phase=mode==0?(f.Length>5?f[5]:0f):(f.Length>3?f[3]:0f);int ease=mode==0?(f.Length>6?(int)f[6]:0):(f.Length>4?(int)f[4]:0);float z=GPReaderILerp(0,1,1-MathF.Abs(GPReaderMod(q*2*speed+phase,2)-1),ease);if(mode==0&&f.Length>=4)pos+=Vector2.Lerp(new Vector2(f[0],f[1]),new Vector2(f[2],f[3]),z);else if(mode==1&&f.Length>=4)size*=Vector2.Lerp(new Vector2(f[0],f[1]),new Vector2(f[2],f[3]),z);else rotation+=Lerp(f[0],f[1],z);continue;
            }
            if((key=="oscrgb"||key=="oschsv")&&f.Length>=3)
            {
                float speed=f.Length>3?f[3]:1f,phase=f.Length>4?f[4]:0f;int ease=f.Length>5?(int)f[5]:0;float z=GPReaderILerp(0,1,1-MathF.Abs(GPReaderMod(q*2*speed+phase,2)-1),ease);if(key=="oschsv"){Vector3 hsv=GPReaderRgbToHsv(color);hsv=Vector3.Lerp(hsv,new Vector3(f[0],f[1],f[2]),z);color=GPReaderHsvToRgb(hsv.X,hsv.Y,hsv.Z,color.W);}else color=Vector4.Lerp(color,new Vector4(f[0],f[1],f[2],1),z);continue;
            }
            if((key=="randmove"||key=="rndmove"||key=="randscale"||key=="rndscale"||key=="randsize"||key=="rndsize"||key=="randrot"||key=="rndrot"||key=="randzoom"||key=="rndzoom")&&f.Length>=1)
            {
                int mode=(key.Contains("scale")||key.Contains("size"))?1:(key.Contains("rot")?2:(key.Contains("zoom")?3:0));float speed=f[0],ax=f.Length>1?f[1]:.1f,ay=f.Length>2?f[2]:ax,to=f.Length>3?f[3]:0f,t0=q*speed+randomOffset*10000f+to,nx=GPReaderAnimatePerlin(t0),ny=GPReaderAnimatePerlin(t0+100f);
                if(mode==0)pos+=new Vector2((nx*2-1)*ax,(ny*2-1)*ay);else if(mode==1)size*=Vector2.One+new Vector2(nx*ax,ny*ay);else if(mode==2)rotation+=Lerp(ax,ay,nx);else{float z=nx,m=1f;if(ax>0)m=1+z*ay;else if(ax<0)m=1/Math.Max(1e-6f,1+z*ay);else{float zz=z*2-1;m=zz<=0?1+MathF.Abs(zz*ay):1/Math.Max(1e-6f,1+zz*ay);}size*=m;}continue;
            }
            if((key=="play"||key=="loop")&&f.Length>=1)
            {
                float st=f[0],en=f.Length>1?f[1]:-1,frames=f.Length>2?f[2]:-1,startFrame=f.Length>3?f[3]:0;if(en==-1)en=info.RelativeTime+st;useLocal=true;if(key=="loop")localTime=GPReaderMod((p-st)/Math.Max(1e-6f,en-st)*info.RelativeTime,info.RelativeTime);else{localTime=Math.Clamp((p-st)/Math.Max(1e-6f,en-st),0,1)*info.RelativeTime;if(localTime<=0||localTime>=info.RelativeTime)level*=0;}if(frames!=-1)animationFrame=MathF.Floor(startFrame+localTime*frames/Math.Max(1e-6f,info.RelativeTime));continue;
            }
        }
        level=Math.Max(0,level);
    }

    private bool GPReaderDrawProjectedElement(CommandList cl,GPReaderSlideElement el,GPReaderContentInfo info,float phase01,int frameCount,Vector2 projectionPos,float rayFade,float rain,float cx,float cy,int W,int H,bool rawContentOnly=false)
    {
        if(el==null||info==null||string.IsNullOrWhiteSpace(el.Name)||!atlasCache.TryGetLoaded(el.Name,out var ae)||ae?.View==null)return false;
        GPReaderEvalElement(el,info,phase01,frameCount,out Vector2 p,out Vector2 sz,out float rot,out Vector4 col,out float level,out bool keepAspect,out float anim);if(level<=.0001f)return false;
        Vector2 ownerSize=info.Size,framePx=new(Math.Max(1f,ae.SourceW),Math.Max(1f,ae.SourceH));float u0=ae.U0,v0=ae.V0,u1=ae.U1,v1=ae.V1;
        if(el.Kind.Equals("text",StringComparison.OrdinalIgnoreCase))
        {
            // PearlContent.Text.CreateMesh(): nx*ny quads over a unit grid, each selecting one of
            // 50 horizontal glyph cells. MaskSource's 16x transform cancels magicScale exactly,
            // therefore the final world footprint is owner.size * state.size.
            int nx=Math.Max(1,el.TextNx),ny=Math.Max(1,el.TextNy),count=nx*ny;Vector2 textDims=ownerSize*sz,textCenter=projectionPos+ownerSize*p;
            float textAng=-rot*MathF.PI/180f,textCc=MathF.Cos(textAng),textSs=MathF.Sin(textAng);Vector2 TextRotate(Vector2 q)=>textCenter+new Vector2(q.X*textCc-q.Y*textSs,q.X*textSs+q.Y*textCc);
            var textVerts=new List<Pass3Vertex>(count*4);var textIndices=new List<ushort>(count*6);int seed=HashCode.Combine(info.FilePath?.GetHashCode()??0,(int)el.TextSeed,info.RandomOffset.GetHashCode());int blankRun=0;
            for(int gi=0;gi<count;gi++)
            {
                float rr=GPReaderHash01(seed,gi*2+1);int lo=el.TextFont>0?26:0,hi=el.TextFont>0?47:14,glyph=lo+(int)MathF.Floor(rr*Math.Max(1,hi-lo));glyph=Math.Clamp(glyph,lo,hi-1);
                // Source inserts occasional blank quads with increasing 3% probability per run.
                float br=GPReaderHash01(seed,gi*2+2);bool blank=br>1f-.03f*blankRun;if(blank){blankRun=0;continue;}blankRun++;
                int gx=gi%nx,gy=gi/nx;float x0=(gx/(float)nx-.5f)*textDims.X,x1=((gx+1)/(float)nx-.5f)*textDims.X;float y1=(.5f-gy/(float)ny)*textDims.Y,y0=(.5f-(gy+1)/(float)ny)*textDims.Y;
                Vector2 textA=TextRotate(new Vector2(x0,y0)),textB=TextRotate(new Vector2(x0,y1)),textC=TextRotate(new Vector2(x1,y1)),textD=TextRotate(new Vector2(x1,y0));float gu0=glyph/50f,gu1=(glyph+1)/50f;Vector4 tc=col;tc.W=Math.Clamp(level*rayFade,0f,1f);ushort z=(ushort)textVerts.Count;
                textVerts.Add(P3V(textA,new Vector2(gu0,0),tc,textA,cx,cy,W,H));textVerts.Add(P3V(textB,new Vector2(gu0,1),tc,textB,cx,cy,W,H));textVerts.Add(P3V(textC,new Vector2(gu1,1),tc,textC,cx,cy,W,H));textVerts.Add(P3V(textD,new Vector2(gu1,0),tc,textD,cx,cy,W,H));textIndices.Add(z);textIndices.Add((ushort)(z+1));textIndices.Add((ushort)(z+2));textIndices.Add(z);textIndices.Add((ushort)(z+2));textIndices.Add((ushort)(z+3));
            }
            if(textVerts.Count==0)return false;Vector2 textProjectionMaskSize=info.RawSize;Vector4 textFlags=new(info.DebugMode?1f:0f,info.Opaque?1f:0f,1f,0f);int textPassKind=rawContentOnly?53:52;return DrawPass3Mesh(cl,textVerts,textIndices,textPassKind,ae.View,rain,new Vector4(projectionPos.X,projectionPos.Y,Math.Max(1,textProjectionMaskSize.X),Math.Max(1,textProjectionMaskSize.Y)),false,W,H,grabOverride:activeCameraBindings?.GrabView,p2:textFlags);
        }
        if(el.Kind.Equals("soundvisual",StringComparison.OrdinalIgnoreCase))
        {
            // PearlContent.SoundVisual.CreateMesh(): 31 segments -> 32 vertical pairs. The actual game
            // samples AudioClip data every 8 samples; standalone preview has no Rain World AudioSource,
            // so keep the exact mesh topology and envelope while driving a deterministic spectrum from
            // the content playhead. This preserves the source silhouette/layout instead of a flat divider.
            const int seg=31,pairs=32;Vector2 soundDims=keepAspect?Vector2.One*Math.Min(ownerSize.X,ownerSize.Y)*sz:ownerSize*sz;Vector2 soundCenter=projectionPos+ownerSize*p;
            float soundAng=-rot*MathF.PI/180f,soundCc=MathF.Cos(soundAng),soundSs=MathF.Sin(soundAng);Vector2 SoundRotate(Vector2 q)=>soundCenter+new Vector2(q.X*soundCc-q.Y*soundSs,q.X*soundSs+q.Y*soundCc);
            var sv=new List<Pass3Vertex>(pairs*2);var si=new List<ushort>(seg*6);Vector4 sc=col;sc.W=Math.Clamp(level*rayFade,0f,1f);
            for(int j=0;j<pairs;j++)
            {
                float t=j/(float)pairs;float env=1f-MathF.Abs(t-.5f)*2f;float wave=(MathF.Sin(frameCount*.19f+j*.73f)+MathF.Sin(frameCount*.071f+j*1.91f)*.35f)*.5f+.5f;float amp=Math.Clamp(wave,0f,1f)*.5f*env;
                float x=Lerp(-.5f,.5f,t),y=amp;Vector2 lo=SoundRotate(new Vector2(x,-.04f+y)*soundDims),hi=SoundRotate(new Vector2(x,.04f+y)*soundDims);float v=t;
                sv.Add(P3V(lo,new Vector2(u0,Lerp(v0,v1,v)),sc,lo,cx,cy,W,H));sv.Add(P3V(hi,new Vector2(u1,Lerp(v0,v1,v)),sc,hi,cx,cy,W,H));
                if(j<seg){ushort z=(ushort)(j*2);si.Add(z);si.Add((ushort)(z+1));si.Add((ushort)(z+2));si.Add((ushort)(z+1));si.Add((ushort)(z+3));si.Add((ushort)(z+2));}
            }
            Vector4 soundFlags=new(info.DebugMode?1f:0f,info.Opaque?1f:0f,0,0);Vector2 soundProjectionMaskSize=info.RawSize;int soundPassKind=rawContentOnly?53:52;
            return DrawPass3Mesh(cl,sv,si,soundPassKind,ae.View,rain,new Vector4(projectionPos.X,projectionPos.Y,Math.Max(1,soundProjectionMaskSize.X),Math.Max(1,soundProjectionMaskSize.Y)),false,W,H,grabOverride:activeCameraBindings?.GrabView,p2:soundFlags);
        }
        if(el.Kind.Equals("atlas",StringComparison.OrdinalIgnoreCase))
        {
            float fw=Math.Max(1f,el.AtlasW),fh=Math.Max(1f,el.AtlasH),nf=Math.Max(1f,el.AtlasFrames),fr=GPReaderMod(MathF.Floor(anim),nf),fx=GPReaderMod(fr,fw),fy=MathF.Floor(fr/fw);float du=(u1-u0)/fw,dv=(v1-v0)/fh;u0+=fx*du;u1=u0+du;v1-=fy*dv;v0=v1-dv;framePx=new Vector2(Math.Max(1f,ae.SourceW/fw),Math.Max(1f,ae.SourceH/fh));
        }
        // PearlContent.GetScale() multiplies by magicScale=1/16, but MaskSource.setGameObjectScale
        // multiplies that transform by its own magicScale=16 before rendering the unit quad. Those
        // factors cancel. The previous standalone port kept the 1/16 but had no MaskSource 16x step,
        // making every projected image/atlas element sixteen times too small.
        Vector2 dims;if(keepAspect){Vector2 aspect=framePx/Math.Max(framePx.X,framePx.Y);dims=sz*Math.Min(ownerSize.X,ownerSize.Y)*aspect;}else dims=sz*ownerSize;
        if(MathF.Abs(dims.X)<.01f||MathF.Abs(dims.Y)<.01f)return false;Vector2 center=projectionPos+ownerSize*p;
        float ang=-rot*MathF.PI/180f,cs=MathF.Cos(ang),sn=MathF.Sin(ang);Vector2 R(float x,float y)=>center+new Vector2(x*cs-y*sn,x*sn+y*cs);float hw=dims.X*.5f,hh=dims.Y*.5f;
        Vector2 a=R(-hw,hh),b=R(hw,hh),c=R(hw,-hh),d=R(-hw,-hh);col.W=Math.Clamp(level*rayFade,0f,1f);var vv=new List<Pass3Vertex>(4){P3V(a,new Vector2(u0,v1),col,a,cx,cy,W,H),P3V(b,new Vector2(u1,v1),col,b,cx,cy,W,H),P3V(c,new Vector2(u1,v0),col,c,cx,cy,W,H),P3V(d,new Vector2(u0,v0),col,d,cx,cy,W,H)};var ii=new List<ushort>{0,1,2,0,2,3};Vector4 flags=new(info.DebugMode?1f:0f,info.Opaque?1f:0f,0,0);
        // PearlContent's projection/crop sprite uses _size (RawSize), while element transforms and
        // PearlReader ray bounds use size = _size * globalScale. Keep those two contracts separate.
        Vector2 projectionMaskSize=info.RawSize;
        int passKind=rawContentOnly?53:52;return DrawPass3Mesh(cl,vv,ii,passKind,ae.View,rain,new Vector4(projectionPos.X,projectionPos.Y,Math.Max(1,projectionMaskSize.X),Math.Max(1,projectionMaskSize.Y)),false,W,H,grabOverride:activeCameraBindings?.GrabView,p2:flags);
    }

    private bool GPReaderDrawProjectionComposite(CommandList cl,GPReaderContentInfo info,Vector2 projectionPos,float rayFade,float rain,float cx,float cy,int W,int H,TextureView pearlGrab)
    {
        if(info==null||pearlGrab==null||rayFade<=.0001f)return false;Vector2 raw=info.RawSize;float width=Math.Max(1f,raw.X*1.2f),height=Math.Max(1f,raw.Y*1.2f);float left=-width*.5f,right=width*.5f,bottom=-height*.5f,top=height*.5f;
        Vector2 a=projectionPos+new Vector2(left,top),b=projectionPos+new Vector2(right,top),c=projectionPos+new Vector2(right,bottom),d=projectionPos+new Vector2(left,bottom);Vector4 vc=new(info.RandomOffset,info.RandomOffset2,1f,rayFade);
        var vv=new List<Pass3Vertex>(4){P3V(a,new Vector2(0,1),vc,a,cx,cy,W,H),P3V(b,new Vector2(1,1),vc,b,cx,cy,W,H),P3V(c,new Vector2(1,0),vc,c,cx,cy,W,H),P3V(d,new Vector2(0,0),vc,d,cx,cy,W,H)};var ii=new List<ushort>{0,1,2,0,2,3};Vector4 flags=new(info.DebugMode?1f:0f,info.Opaque?1f:0f,0,0);
        return DrawPass3Mesh(cl,vv,ii,54,pearlGrab,rain,Vector4.Zero,false,W,H,grabOverride:activeCameraBindings?.GrabView,p2:flags);
    }

    private void GPReaderUpdateProjection(GPPearlReaderState s,Vector2 projectionPos)
    {
        s.ProjectionInProgress=true;
        // PlayPearl() calls UpdateRayPos before it starts calibration/current content. Preserve the
        // source's first-frame zero-size ray burst by updating from the previous projectionSize first.
        float oldHx=s.ProjectionSize.X*.5f,oldHy=s.ProjectionSize.Y*.5f;
        for(int i=0;i<s.RayPos.Length;i++){s.LastRayPos[i]=s.RayPos[i];s.RayPos[i]=projectionPos+new Vector2(Lerp(-oldHx,oldHx,GP01(ref s.Rng)),Lerp(-oldHy,oldHy,GP01(ref s.Rng)));}
        s.ProjectLife++;bool calibration=s.ProjectLife<=s.CalibrationMax;int phase=calibration?s.ProjectLife:s.ProjectLife-s.CalibrationMax;int phaseMax=calibration?s.CalibrationMax:s.ContentMax;phase=Math.Clamp(phase,0,phaseMax);
        s.ActiveInfo=calibration?s.CalibrationInfo:s.ContentInfo;s.ProjectionSize=calibration?s.CalibrationSize:s.ContentSize;float fade=Math.Max(1f,s.ActiveInfo?.FadeTime??20f);
        s.RayFade=Math.Clamp(Math.Min(phase/fade,(phaseMax-phase)/fade),0f,1f);s.ProgressBar=calibration?0f:Math.Clamp(phase/(float)Math.Max(1,s.ContentMax),0f,1f);
    }

    private void GPReaderStep(LevelDocument doc,IntegratedDevToolsState state,GPPearlReaderState s,Vector2 basep,Vector2 projectionPos,double now)
    {
        s.LastClawPos=s.ClawPos;s.LastTargetPos=s.TargetPos;s.LastTargetDir=s.TargetDir;s.LastClawClosed=s.ClawClosed;s.LastProgressBar=s.ProgressBar;s.LastArmExtended=s.ArmMax<=0?0f:Math.Clamp(s.Arm/(float)s.ArmMax,0f,1f);
        if(s.Delay>0){s.Delay--;return;}
        // PerformAction updates status only once delay is finished. During every reset delay the last
        // status color stays frozen, matching PearlReader.cs instead of inventing a new pulse state.
        s.StatusColor=s.ContentLoaded?new Vector4(.355f,.31f,.87f,1f):new Vector4(1.058f,.73f,.368f,1f)*(MathF.Sin((float)(now*40.0)*.03f)*.5f+.5f);s.StatusColor.W=1f;s.StatusInitialized=true;
        s.ProjectionInProgress=false;s.MovedPearl=false;s.ProgressBar=s.ContentLoaded?(s.ProjectLife<=s.CalibrationMax?0f:Math.Clamp((s.ProjectLife-s.CalibrationMax)/(float)Math.Max(1,s.ContentMax),0f,1f)):0f;
        if(s.TargetPearl!=null&&!state.Objects.Contains(s.TargetPearl)){s.TargetPearl=null;GPReaderSetAction(doc,s,0,basep);return;}
        if(s.Action==0)
        {
            if(GPReaderTryAcquirePearl(doc,state,s,basep,now))GPReaderNextAction(doc,s,basep);
        }
        else if(s.Action==1)
        {
            GPTickCounter(ref s.Arm,s.ArmMax,true);GPReaderSetTargetToPearl(doc,s,now,true);GPReaderMoveClaw(s,basep);if(GPCounterFinished(s.Arm,s.ArmMax,true))GPReaderNextAction(doc,s,basep);
        }
        else if(s.Action==2)
        {
            var ps=GPReaderTargetState(doc,s,now);if(ps!=null){float n=Math.Clamp(s.HaltPearl/5f,0f,1f);ps.Vel=Vector2.Lerp(ps.Vel,Vector2.UnitY,n);s.MovedPearl=true;}GPReaderSetTargetToPearl(doc,s,now,false);GPReaderMoveClaw(s,basep);GPTickCounter(ref s.HaltPearl,5,true);if(s.HaltPearl>=5)GPReaderNextAction(doc,s,basep);
        }
        else if(s.Action==3)
        {
            GPTickCounter(ref s.Arm,s.ArmMax,false);GPReaderMoveClaw(s,basep);GPReaderMovePearl(doc,s,now);if(GPCounterFinished(s.Arm,s.ArmMax,false))GPReaderNextAction(doc,s,basep);
        }
        else if(s.Action==4)
        {
            GPReaderMovePearl(doc,s,now);s.ContentLoaded=s.TargetPearl!=null;s.ProjectLife=0;GPReaderPrepareContent(s);GPReaderNextAction(doc,s,basep);
        }
        else if(s.Action==5)
        {
            GPReaderMovePearl(doc,s,now);GPReaderUpdateProjection(s,projectionPos);if(s.ProjectLife>=s.ProjectMax)GPReaderNextAction(doc,s,basep);
        }
        else if(s.Action==6)
        {
            GPTickCounter(ref s.Arm,s.ArmMax,true);GPReaderMoveClaw(s,basep);GPReaderMovePearl(doc,s,now);if(GPCounterFinished(s.Arm,s.ArmMax,true)){if(s.TargetPearl!=null&&consumableStates.TryGetValue(s.TargetPearl,out var released))released.Captured=false;s.TargetPearl=null;GPReaderNextAction(doc,s,basep);}
        }
        s.ClawClosed=Lerp(s.ClawClosed,s.MovedPearl?1f:0f,.1f);
    }

    private bool RenderGameplayWatcherPass2(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        string t=o.Type??"";double now=ObjectRuntimeTime(o,atm);float grav=CBRoomGravity(state,now);Vector4 black=PalettePixel(pal,0,0),fog=PalettePixel(pal,30,4);
        if(t.Equals("BallToy",StringComparison.OrdinalIgnoreCase))
        {
            var s=GPGetWatcherToy(o,t);double ticks=(s.LastTime<0?1.0/40:Math.Max(0,now-s.LastTime))*40+s.Carry;int n=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int i=0;i<n;i++){GPStepToy(doc,s,26,grav,.9f,.8f);s.LastRot=s.Rot;if(MathF.Abs(s.Vel.X)>.01f)s.Rot-=s.Vel.X/(2*MathF.PI*26f*5f);}Vector4 c=Vector4.Lerp(Vector4.Lerp(black,new Vector4(.6f,.1f,.4f,1),.3f),fog,.2f);float rot01=CustomMod360(s.Rot)/360f;Vector4 vc=new(c.X,c.Y,c.Z,rot01);DrawPass3Quad(cl,Vector2.Lerp(s.Last,s.Pos,.5f),52f,52f,0,vc,40,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);return true;
        }
        if(t.Equals("SpinToy",StringComparison.OrdinalIgnoreCase))
        {
            var s=GPGetWatcherToy(o,t);double ticks=(s.LastTime<0?1.0/40:Math.Max(0,now-s.LastTime))*40+s.Carry;int n=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int i=0;i<n;i++){GPStepToy(doc,s,16,grav,.5f,.45f);s.Spin+=.03f;s.Unstable=Math.Clamp(s.Unstable+.001f,0,1);s.Vel.X+=MathF.Sin((s.Spin+s.Rng*.001f)*15f)*.1f*(1-s.Unstable);}Vector2 p=s.Pos-new Vector2(0,18);float lr=MathF.Sin((s.Spin+s.Rng*.001f)*15),tb=MathF.Cos((s.Spin+s.Rng*.001f)*15);Vector4 c=Vector4.Lerp(Vector4.Lerp(black,new Vector4(.6f,.1f,.4f,1),.1f),fog,.2f);DrawFutileSprite(cl,"LizardLowerTeeth3.2",p,.5f,.5f,180+lr*50,c,.5f,1.07f,cx,cy,W,H);DrawFutileSprite(cl,"Cicada8body",p,.5f,.5f,lr*50,c,.5f,.5f,cx,cy,W,H);float tilt=Math.Clamp(tb*.1f*.5f+.5f,0,1),phase=CustomMod360(s.Spin*360f)/360f;DrawPass3Quad(cl,p,64f,64f,lr*50,new Vector4(tilt,0,0,phase),43,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false,.5f,-.25f);int glyph=(int)(s.Rng%10);DrawFutileSprite(cl,$"BigGlyph{glyph}",p,.8f,.8f,CustomMod360(s.Spin*360f),Vector4.One,.5f,.5f,cx,cy,W,H);return true;
        }
        if(t.Equals("SoftToy",StringComparison.OrdinalIgnoreCase))
        {
            var s=GPGetWatcherToy(o,t);double ticks=(s.LastTime<0?1.0/40:Math.Max(0,now-s.LastTime))*40+s.Carry;int n=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int k=0;k<n;k++){GPStepToy(doc,s,22.5f,grav,.3f,.3f);for(int i=0;i<s.Heads.Length;i++)s.Heads[i]=Vector2.Lerp(s.Heads[i],s.Pos+s.HeadOff[i],.1f);}Vector4 body=Vector4.Lerp(Vector4.Lerp(black,new Vector4(.85f,.306f,.669f,1),.75f),fog,.2f);Vector4 head=Vector4.Lerp(Vector4.Lerp(black,new Vector4(1,.406f,.469f,1),.75f),fog,.2f);Vector4 neckHi=Vector4.Lerp(Vector4.Lerp(black,new Vector4(1f,.6f,1f,1),.75f),fog,.2f);DrawPass3Quad(cl,s.Pos,58.5f,58.5f,0,new Vector4(body.X,body.Y,body.Z,.37f),41,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);for(int i=0;i<5;i++){Vector2 hp=s.Heads[i];Vector2 p1=s.Pos+SafeNormalize(hp-s.Pos,Vector2.UnitY)*20.25f;Vector2 perp=new(-(hp-p1).Y,(hp-p1).X);perp=SafeNormalize(perp,Vector2.UnitX);Vector2 prev=p1;for(int j=0;j<30;j++){float u=(j+1)/31f;float wave=(MathF.Sin(i+u*MathF.PI*5f))*((MathF.Sin(u*MathF.PI*2f+4.712389f)*.5f+.5f))*2f;Vector2 q=new Vector2(Lerp(p1.X,hp.X,u*u),Lerp(p1.Y,hp.Y,u))+perp*wave;Vector4 nc=Vector4.Lerp(body,neckHi,u);DrawGameplayLine(cl,prev,q,2.2f,nc,cx,cy,W,H);prev=q;}float rv=((s.Rng+(uint)(i*977))%1000)/1000f;Vector4 hc=Vector4.Lerp(body,head,rv);DrawPass3Quad(cl,hp,45f,45f,0,new Vector4(hc.X,hc.Y,hc.Z,rv),41,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);DrawPass3Quad(cl,hp,18f,18f,0,new Vector4(hc.X,hc.Y,hc.Z,rv),42,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);}return true;
        }
        if(t.Equals("WeirdToy",StringComparison.OrdinalIgnoreCase))
        {
            var s=GPGetWatcherToy(o,t);double ticks=(s.LastTime<0?1.0/40:Math.Max(0,now-s.LastTime))*40+s.Carry;int n=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int k=0;k<n;k++)GPStepToy(doc,s,14,grav,.3f,.1f,true);Vector4 c=Vector4.Lerp(Vector4.Lerp(black,new Vector4(.244f,.149f,.071f,1),.75f),fog,.2f);Vector4 dark=Vector4.Lerp(Vector4.Lerp(black,new Vector4(.125f,.053f,.036f,1),.75f),fog,.2f);Vector4 green=Vector4.Lerp(Vector4.Lerp(black,new Vector4(.15f,.206f,.176f,1),.75f),fog,.2f);Vector2 d=s.Pos2-s.Pos;float dist=MathF.Max(.001f,d.Length()),ang=RwVecToDeg(d);float maxD=36f,minD=12f;float y=MathF.Max((maxD-dist)/(maxD-minD),.1f);DrawPass3Quad(cl,s.Pos,28f,28f,0,new Vector4(c.X,c.Y,c.Z,.6f),46,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);DrawPass3Quad(cl,s.Pos+new Vector2(-2,2)*2.8f,19.6f,19.6f,0,new Vector4((c*1.3f).X,(c*1.3f).Y,(c*1.3f).Z,.7f),46,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);DrawGameplayLine(cl,s.Pos,s.Pos2,MathF.Max(2f,4.5f*y),c*.8f,cx,cy,W,H);int ni=0;foreach(var no in s.Nails){Vector2 q=s.Pos2+GPRotateRW(no*14f*new Vector2(1,y),ang);float nv=s.NailVar.Length>ni?s.NailVar[ni].Y:.5f;Vector4 nc=Vector4.Lerp(dark,green,nv);float na=ang+(nv*2-1)*10*(1+y*y*2);DrawPass3Quad(cl,q,4.2f,4.2f,na,new Vector4(nc.X,nc.Y,nc.Z,.55f),46,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);DrawFutileSprite(cl,"SmallSpear",q,.5f,.5f,na,nc,.55f,.08f,cx,cy,W,H);ni++;}return true;
        }
        if(t.Equals("PrinceBulb",StringComparison.OrdinalIgnoreCase))
        {
            Vector2 h=o.Handle.LengthSquared()>.001f?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",0),FieldFloat(o,"handlePos.y",100));float rad=Math.Max(10,h.Length());Vector2 f=SafeNormalize(h,Vector2.UnitY),side=new(-f.Y,f.X),p=o.Pos;Vector4 eye=Vector4.Lerp(black,new Vector4(.2f,.45f,1,1),.9f);for(int pet=0;pet<4;pet++){float ang=pet*MathF.PI*.5f;Vector2 axis=side*MathF.Cos(ang)+f*MathF.Sin(ang)*.22f;Vector2 prev=p;for(int j=1;j<=24;j++){float u=j/24f,sn=MathF.Sin(u*MathF.PI),taper=MathF.Pow(MathF.Max(0,sn),.7f);Vector2 q=p+f*(MathF.Cos((u-.5f)*MathF.PI)*rad*.72f)+axis*(taper*rad*.52f);float w=MathF.Max(1.5f,rad*.13f*taper);DrawGameplayLine(cl,prev,q,w,black,cx,cy,W,H);prev=q;}for(int j=0;j<12;j++){float u=j/11f;Vector2 q=p+f*(u*rad*.58f)+axis*(MathF.Sin(u*MathF.PI)*rad*.18f);DrawFutileSprite(cl,"Futile_White",q,.18f,.18f,0,Vector4.Lerp(black,eye,MathF.Sqrt(1-u)),.5f,.5f,cx,cy,W,H);}}return true;
        }
        if(t.StartsWith("ARZapper",StringComparison.OrdinalIgnoreCase))
        {
            // Watcher.ARZapper.cs parity: the object is an IntRect expanded by -5/+25 world px,
            // has a foreground field + separate ForegroundLights glow sprite, and spawns one
            // soft-edge Watcher.WallLight for every exposed side. Do not replace that with one
            // radial LightSource; that was the main reason the old preview looked nothing like RW.
            Vector2 h=o.Handle.LengthSquared()>.001f?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",40),FieldFloat(o,"handlePos.y",40));
            Vector2 end=o.Pos+h;
            int rectLeft=(int)MathF.Floor(MathF.Min(o.Pos.X,end.X)/20f),rectRight=(int)MathF.Floor(MathF.Max(o.Pos.X,end.X)/20f);
            int rectBottom=(int)MathF.Floor(MathF.Min(o.Pos.Y,end.Y)/20f),rectTop=(int)MathF.Floor(MathF.Max(o.Pos.Y,end.Y)/20f);
            float l=rectLeft*20f-5f,b=rectBottom*20f-5f,r=rectRight*20f+25f,top=rectTop*20f+25f;
            Vector2 center=new((l+r)*.5f,(b+top)*.5f);float fw=r-l,fh=top-b;
            int direction=t.EndsWith("Horizontal",StringComparison.OrdinalIgnoreCase)?1:(t.EndsWith("Vertical",StringComparison.OrdinalIgnoreCase)?0:2);

            int widthTiles=1+Math.Max(0,rectRight-rectLeft),heightTiles=1+Math.Max(0,rectTop-rectBottom);
            int nUp=0,nDown=0,nLeft=0,nRight=0;
            for(int x=0;x<widthTiles;x++)
            {
                if(TerrainType(doc,rectLeft+x,rectTop+1)!=0)nUp++;
                if(TerrainType(doc,rectLeft+x,rectBottom-1)!=0)nDown++;
            }
            for(int y=0;y<heightTiles;y++)
            {
                if(TerrainType(doc,rectLeft-1,rectBottom+y)!=0)nLeft++;
                if(TerrainType(doc,rectRight+1,rectBottom+y)!=0)nRight++;
            }
            bool fullyEnclosed=nUp==widthTiles&&nDown==widthTiles&&nLeft==heightTiles&&nRight==heightTiles;
            bool up=false,down=false,left=false,right=false;
            int exposed=4;
            if(fullyEnclosed)exposed=0;
            else
            {
                up=nUp>(widthTiles-1)*.6000000238f;down=nDown>(widthTiles-1)*.6000000238f;
                left=nLeft>(heightTiles-1)*.6000000238f;right=nRight>(heightTiles-1)*.6000000238f;
                if(up||widthTiles<=1)exposed--;if(down||widthTiles<=1)exposed--;if(left||heightTiles<=1)exposed--;if(right||heightTiles<=1)exposed--;
            }
            bool oneSide=direction!=2&&(direction==1?(!left||!right):!(up&&down));
            float rotation=direction==2?0f:(direction==1?(right?90f:270f):(down?180f:0f));
            float drawW=direction==1?fh:fw,drawH=direction==1?fw:fh;
            float ratio=direction==1?fh/MathF.Max(1f,fw):fw/MathF.Max(1f,fh);

            if(!gpZappers.TryGetValue(o,out var zs)){zs=new GPZapperState{Rng=(uint)Math.Max(1,HashCode.Combine(o.Pos.X,o.Pos.Y,t)),Disturbance=((HashCode.Combine(o.Pos.X,o.Pos.Y)&0xFFFF)/65535f)*50000f};gpZappers[o]=zs;}
            double elapsed=zs.Last<0?1.0/40.0:Math.Clamp(now-zs.Last,0.0,.25);zs.Last=now;double tickf=elapsed*40.0+zs.Carry;int ticks=Math.Clamp((int)Math.Floor(tickf),0,10);zs.Carry=(float)(tickf-Math.Floor(tickf));
            int power=grav>.5f?1:0; // BrokenZeroG preview power is already represented by room gravity in the standalone atmosphere.
            for(int k=0;k<ticks;k++)
            {
                zs.LastTemp=zs.Temp;zs.LastCooling=zs.Cooling;if(zs.ShortTicks>0){zs.ShortTicks--;power=0;}
                float heatLerp=Lerp(.004f+(1f-zs.Temp)*.01f,.006f,power);zs.Temp=Lerp(zs.Temp,power,heatLerp);
                float coolLerp=Lerp(.1f,.002f,zs.Temp);zs.Cooling=Lerp(zs.Cooling,1-power,coolLerp);
                zs.Disturbance+=Math.Clamp((.11f-(zs.ShortTicks/240f))/.01f,0f,1f);
            }
            float interp=Math.Clamp(zs.Carry,0f,1f);float temp=Lerp(zs.LastTemp,zs.Temp,interp),cool=Lerp(zs.LastCooling,zs.Cooling,interp);Vector4 encoded=new(temp,cool,MathF.Max(.0001f,ratio),1f);
            Vector2 drawCenter=ApplyDepthExact(center,-3f,cx,cy);
            float rain=ObjectShaderTime(o,atm);float variant=direction==2?2f:(oneSide?1f:0f);
            // ARZapper owns a GrabPass. The foreground field samples the screen as it existed before
            // the field itself was drawn. Keep that pre-field grab for sprite 0.
            DrawPass3Quad(cl,drawCenter,drawW,drawH,rotation,encoded,45,extraWhiteView,rain,new Vector4(variant,0,0,0),cx,cy,W,H,false,grabOverride:activeCameraBindings?.GrabView);

            float lightValue=Lerp(Math.Clamp(temp,0f,1f),Math.Clamp(temp*2f-1f,0f,1f),cool)*.7f;
            float lightHue=.99f-(lightValue/.7f)*.04f;const float lightSat=.7f;
            void DrawZapWallLight(Vector2 pos,Vector2 wr,Vector2 wu,Vector2 one)
            {
                if(lightValue<=.0001f)return;
                Vector4 lc=Hsl(lightHue,lightSat,lightValue*.5f);float orientation=(MathF.Atan2(wr.X,wr.Y)+MathF.PI)/(MathF.PI*2f);lc.W=orientation;
                var vv=new List<Pass3Vertex>(81);var ii=new List<ushort>(384);
                for(int xx=0;xx<=8;xx++)
                {
                    float tx=xx/8f;Vector2 aa=Vector2.Lerp(Vector2.Lerp(Vector2.Zero,wu,-.05f),Vector2.Lerp(wr,one,-.05f),tx);Vector2 bb=Vector2.Lerp(wu,one,Lerp(-.3f,1.3f,tx));
                    for(int yy=0;yy<=8;yy++){float ty=yy/8f;Vector2 wp=pos+Vector2.Lerp(aa,bb,ty);vv.Add(P3V(wp,new Vector2(tx,ty),lc,wp/20f,cx,cy,W,H));}
                }
                for(int xx=0;xx<8;xx++)for(int yy=0;yy<8;yy++){ushort ia=(ushort)(xx*9+yy),ib=(ushort)(ia+1),ic=(ushort)((xx+1)*9+yy),id=(ushort)(ic+1);ii.Add(ia);ii.Add(ib);ii.Add(ic);ii.Add(ib);ii.Add(id);ii.Add(ic);}
                // WallLightSoftEdge = WallLight shader with softShadow + softEdge keywords.
                DrawPass3Mesh(cl,vv,ii,5,extraWhiteView,rain,new Vector4(1,0,1,0),false,W,H,grabOverride:activeCameraBindings?.GrabView,oneOne:true);
            }
            const float wallLen=140f;const float wallSide=105f;
            if(exposed>0)
            {
                // Exact FloatRect.GetCorner mapping from Rain World:
                // 0=(left,top), 1=(right,top), 2=(right,bottom), 3=(left,bottom).
                // The previous port treated the corners as bottom-origin in two branches and also
                // reversed the span vectors, so the cones were literally emitted from the wrong
                // sides of the zapper. Mirror SpawnWallLights() verbatim here.
                if(widthTiles>1&&!up)
                {
                    Vector2 p0=new Vector2(l,top)+Vector2.UnitY*-20f;
                    Vector2 wr=new(fw,0f);
                    Vector2 wu=new(-wallSide,wallLen);
                    Vector2 one=new(wr.X+wallSide,wu.Y);
                    DrawZapWallLight(p0,wr,wu,one);
                }
                if(widthTiles>1&&!down)
                {
                    Vector2 p0=new Vector2(r,b)+Vector2.UnitY*20f;
                    Vector2 wr=new(-fw,0f);
                    Vector2 wu=new(wallSide,-wallLen);
                    Vector2 one=new(wr.X-wallSide,wu.Y);
                    DrawZapWallLight(p0,wr,wu,one);
                }
                if(heightTiles>1&&!right)
                {
                    Vector2 p0=new Vector2(r,top)+Vector2.UnitX*-20f;
                    Vector2 wr=new(0f,-fh);
                    Vector2 wu=new(wallLen,wallSide);
                    Vector2 one=new(wu.X,wr.Y-wallSide);
                    DrawZapWallLight(p0,wr,wu,one);
                }
                if(heightTiles>1&&!left)
                {
                    Vector2 p0=new Vector2(l,b)+Vector2.UnitX*20f;
                    Vector2 wr=new(0f,fh);
                    Vector2 wu=new(-wallLen,-wallSide);
                    Vector2 one=new(wu.X,wr.Y+wallSide);
                    DrawZapWallLight(p0,wr,wu,one);
                }
            }
            // Container ordering parity: WallLights are constructed/added from ARZapper's constructor
            // before the ARZapper itself is added to the room. Their ForegroundLights meshes therefore
            // sit before the ARZapperGlow sprite. The glow GrabPass sees the already-lit wall surfaces.
            RefreshLiveGrab(cl);
            DrawPass3Quad(cl,drawCenter,drawW+80f,drawH+80f,rotation,encoded,45,extraWhiteView,rain,new Vector4(3f,0,0,0),cx,cy,W,H,false,grabOverride:activeCameraBindings?.GrabView);
            return true;
        }
        if(t.Equals("DaemonEye",StringComparison.OrdinalIgnoreCase))
        {
            float rad=Math.Max(5,(o.Handle.LengthSquared()>.001f?o.Handle.Length():MathF.Abs(FieldFloat(o,"handlePos.y",100))));int depth=(int)FieldFloat(o,"depth",4);if(!gpDaemonEyes.TryGetValue(o,out var e)){e=new GPEyeState{Rng=(uint)Math.Max(1,HashCode.Combine(o.Pos.X,o.Pos.Y)),Look=o.Pos+new Vector2(100,0)};gpDaemonEyes[o]=e;}float dt=e.Last<0?1/40f:(float)Math.Clamp(now-e.Last,0,.1);e.Last=now;e.LastDir=e.Dir;e.LastEye=e.Eye;e.Eye=Lerp(e.Eye,1f,.09f);float tt=(float)now*.37f+(e.Rng%100)*.1f;e.Look=o.Pos+new Vector2(MathF.Cos(tt),MathF.Sin(tt*.7f))*180;e.Dir=Vector2.Lerp(e.Dir,SafeNormalize(e.Look-o.Pos,Vector2.Zero),.08f);Vector4 cc=new(e.Dir.X*.5f+.5f,e.Dir.Y*.5f+.5f,e.Eye,depth/30f);DrawPass3Quad(cl,o.Pos,rad*4,rad*4,0,cc,44,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);return true;
        }
        if(t.Equals("DaemonCrown",StringComparison.OrdinalIgnoreCase))
        {
            // Assembly parity: one DynamicLevelElement per floor(radius/20), 2x2 scale, horizontal strip.
            // Each element receives property0 = 1-depth/30 and the exact CrownSegment shader shape.
            float rad=Math.Max(.001f,(o.Handle.LengthSquared()>.001f?o.Handle.Length():MathF.Abs(FieldFloat(o,"handlePos.y",100))));
            int depth=Math.Clamp((int)FieldFloat(o,"depth",0),0,30);int n=Math.Max((int)MathF.Floor(rad/20f),1);
            float depthProp=1f-depth/30f;
            for(int i=0;i<n;i++)
            {
                float f=n==1?0f:i/(float)(n-1);
                Vector2 q=o.Pos+Vector2.UnitX*(n==1?0:Lerp(-rad,rad,f));
                // Vanilla only adds player lift when a player is within 60 px. The editor has no player runtime here,
                // so retain just the exact idle sine: sin(clock*.05 + index*100)*2.
                q.Y+=MathF.Sin((float)now*.05f+i*100f)*2f;
                DrawPass3Quad(cl,q,40f,40f,0,new Vector4(depthProp,0,0,1),47,extraWhiteView,ObjectShaderTime(o,atm),Vector4.Zero,cx,cy,W,H,false);
            }
            return true;
        }
        if(t.Equals("DaemonClaw",StringComparison.OrdinalIgnoreCase))
        {
            // Source-parity pass for Watcher.DaemonClaw. Keep the assembly's actual dimensions and
            // motion model: 180/15/140 lengths, perpendicular pre-layout, 32 FABRIK passes and
            // angular inertia. Do not thicken the meshes by eye.
            Vector2 h=o.Handle.LengthSquared()>.001f?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",0),FieldFloat(o,"handlePos.y",100));
            Vector2 dir=SafeNormalize(h,Vector2.UnitY);bool mirrored=dir.X<0f;const float total=335f;
            float[] lens={180f,15f,140f};

            Vector2 RandomClawPos(ref uint rr)
            {
                float aa=GP01(ref rr)*MathF.PI*2f;
                float rad=MathF.Sqrt(GP01(ref rr))*total*.3f;
                return o.Pos+dir*(total*.7f)+new Vector2(MathF.Cos(aa),MathF.Sin(aa))*rad;
            }
            float DeltaAngle(float current,float target)
            {
                float d=(target-current)%360f;if(d>180f)d-=360f;if(d<-180f)d+=360f;return d;
            }
            float LerpAngleLocal(float a,float b,float q)=>a+DeltaAngle(a,b)*Math.Clamp(q,0f,1f);
            float SignedAngleLocal(Vector2 from,Vector2 to)
            {
                float cross=from.X*to.Y-from.Y*to.X;float dot=Vector2.Dot(from,to);
                return MathF.Atan2(cross,dot)*180f/MathF.PI;
            }

            if(!gpDaemonClaws.TryGetValue(o,out var cs) || Vector2.Dot(cs.BaseDir,dir)<.9995f)
            {
                // DaemonClaw's ctor temporarily Random.InitState(0), so every claw receives the same
                // relative procedural setup. Use one fixed deterministic preview stream as the
                // standalone equivalent instead of hashing width/shape per object.
                uint rr=1u;
                cs=new GPClawState{Rng=rr,BaseDir=dir,Last=now};
                cs.Target=RandomClawPos(ref cs.Rng);
                cs.Joint[0]=o.Pos;float acc=0f;for(int i=1;i<4;i++){acc+=lens[i-1];cs.Joint[i]=o.Pos+dir*acc;}
                cs.Ang[0]=RwVecToDeg(dir);cs.LastAng[0]=cs.Ang[0];
                cs.Ang[1]=cs.Ang[2]=0f;cs.LastAng[1]=cs.LastAng[2]=0f;
                gpDaemonClaws[o]=cs;
            }

            double elapsed=cs.Last<0?1.0/40.0:Math.Clamp(now-cs.Last,0.0,.25);cs.Last=now;
            double tickf=elapsed*40.0+cs.Carry;int ticks=Math.Clamp((int)Math.Floor(tickf),0,10);cs.Carry=(float)(tickf-Math.Floor(tickf));
            if(ticks==0 && cs.Ang[0]==0f)ticks=1;
            for(int tick=0;tick<ticks;tick++)
            {
                // No Weaver threads in the standalone preview: vanilla's random retarget branch uses
                // Random.Range(0,200)==1 in this state.
                if(GPRangeInt(ref cs.Rng,0,200)==1)cs.Target=RandomClawPos(ref cs.Rng);

                Vector2 toTarget=SafeNormalize(cs.Target-o.Pos,dir);
                Vector2 sideA=GPRotateRW(toTarget,90f*(mirrored?-1f:1f));
                Vector2 sideB=GPRotateRW(toTarget,90f*(mirrored?1f:-1f));
                float sum=0f;cs.Joint[0]=o.Pos;
                for(int i=1;i<4;i++)
                {
                    sum+=lens[i-1];
                    cs.Joint[i]=o.Pos+(i>2?sideA:sideB)*sum;
                }

                for(int it=0;it<32;it++)
                {
                    cs.Joint[3]=cs.Target;
                    for(int i=2;i>=0;i--){Vector2 nd=SafeNormalize(cs.Joint[i]-cs.Joint[i+1],dir);cs.Joint[i]=cs.Joint[i+1]+nd*lens[i];}
                    cs.Joint[0]=o.Pos;
                    for(int i=1;i<4;i++){Vector2 nd=SafeNormalize(cs.Joint[i]-cs.Joint[i-1],dir);cs.Joint[i]=cs.Joint[i-1]+nd*lens[i-1];}
                }

                for(int i=0;i<3;i++)cs.LastAng[i]=cs.Ang[i];
                Vector2 prevDir=Vector2.UnitY;
                for(int i=0;i<3;i++)
                {
                    cs.Ang[i]+=cs.AngVel[i];
                    Vector2 seg=SafeNormalize(cs.Joint[i+1]-cs.Joint[i],prevDir);
                    float targetAng=i==0?RwVecToDeg(seg):SignedAngleLocal(seg,prevDir);
                    float correction=DeltaAngle(cs.Ang[i],targetAng)*.01f;
                    cs.AngVel[i]*=.9f;cs.AngVel[i]+=correction;prevDir=seg;
                }
            }

            float interp=cs.Carry;
            float ang1=LerpAngleLocal(cs.LastAng[0],cs.Ang[0],interp);
            float ang2=ang1+LerpAngleLocal(cs.LastAng[1],cs.Ang[1],interp);
            float ang3=ang2+LerpAngleLocal(cs.LastAng[2],cs.Ang[2],interp);
            Vector2 drawJ0=o.Pos;
            Vector2 drawJ1=drawJ0+GPDegToVec(ang1)*180f;
            Vector2 drawJ2=drawJ1+GPDegToVec(ang2)*15f;
            Vector2 drawJ3=drawJ2+GPDegToVec(ang3)*140f;
            Vector4 dc=new Vector4(.03137255f,.03137255f,.047058824f,1f);

            // Exact base goo layout class/size: 32 RootBall0..5 sprites in a radius-30 disk,
            // positioned baseDirection * -20. The source seeds the constructor identically.
            uint gr=1u;
            for(int i=0;i<32;i++)
            {
                float ga=GP01(ref gr)*MathF.PI*2f,gd=MathF.Sqrt(GP01(ref gr))*30f,gs=Lerp(1f,1.8f,GP01(ref gr));
                Vector2 q=o.Pos-dir*20f+new Vector2(MathF.Cos(ga),MathF.Sin(ga))*gd;
                DrawFutileSprite(cl,$"RootBall{i%6}",q,gs,gs,0f,dc,.5f,.7f,cx,cy,W,H);
            }

            void DrawSectionStrip(IReadOnlyList<Vector2> left,IReadOnlyList<Vector2> right,Vector4 col)
            {
                if(left==null||right==null||left.Count<2||right.Count<left.Count)return;
                var vv=new List<ColorVertex>((left.Count-1)*4);var ii=new List<ushort>((left.Count-1)*6);
                for(int i=0;i<left.Count-1;i++)AddQuad(vv,ii,left[i],right[i],right[i+1],left[i+1],col,cx,cy,W,H);
                DrawShapes(cl,vv,ii);
            }

            // Arm 1: exact MakeLongMeshAtlased(32) geometry from DaemonClaw.InitiateSprites.
            var arm1L=new List<Vector2>(32);var arm1R=new List<Vector2>(32);
            for(int j=0;j<32;j++)
            {
                float u=j/31f;
                float n1=(4f*u*u-4f*u)*-10f;
                float baseW=Lerp(15f,4f,u);
                float pp=Math.Clamp(TriWave(u*2f)*5f,0f,1f); // PingPong(t,.5)*2*5
                float bulge=MathF.Sqrt(Math.Max(0f,-pp*pp+2f*pp));float w=baseW*bulge;
                float saw=(TriWave(u*15f)*Lerp(1f,.2f,u)*10f+Lerp(-.5f,.5f,TriWave(u*8f))*10f)*Lerp(1f,.2f,u);
                float f1=u*20f,sp=(f1-MathF.Floor(f1))*Lerp(1f,.5f,u)*3f;
                float noise=MathF.Abs(GPPseudoNoise(u*5f,0f))*Lerp(1f,.25f,u)*15f;
                float f2=u*30f,sp2=(f2-MathF.Floor(f2))*u*6f;
                float yy=Lerp(-w,180f+w,u);
                Vector2 lv=new Vector2(n1-w-sp-noise,yy),rv=new Vector2(n1+w+saw+sp2,yy);
                float twist=MathF.Pow(1f-u,3.2f)*90f;
                lv=GPRotateRW(lv,twist);rv=GPRotateRW(rv,twist);
                if(mirrored){lv.X=-lv.X;rv.X=-rv.X;}
                arm1L.Add(drawJ0+GPRotateRW(lv,ang1));arm1R.Add(drawJ0+GPRotateRW(rv,ang1));
            }
            DrawSectionStrip(arm1L,arm1R,dc);

            // The 24-pair moving rib/highlight is also a long mesh. Keep its exact 3*(1-t) width.
            Vector4 rib=dc*1.5f;var ribL=new List<Vector2>(24);var ribR=new List<Vector2>(24);
            Vector2 ribPrev=drawJ0+GPRotateRW(mirrored?-Vector2.UnitX:Vector2.UnitX,ang1);
            for(int j=0;j<24;j++)
            {
                double ff=(double)j/24.0*32.0;int i0=Math.Clamp((int)MathF.Floor((float)ff),0,31),i1=Math.Clamp((int)MathF.Ceiling((float)ff),0,31);float ft=(float)ff-MathF.Floor((float)ff);
                Vector2 la=Vector2.Lerp(arm1L[i0],arm1L[i1],ft),ra=Vector2.Lerp(arm1R[i0],arm1R[i1],ft);float u=j/23f;
                float mix=Lerp(.25f,.75f,(MathF.Sin(u*40f-((float)now+interp)*.03f)*(1f-u))*.5f+.5f);
                Vector2 c=Vector2.Lerp(la,ra,mix);Vector2 perp=SafeNormalize(new Vector2(-(c-ribPrev).Y,(c-ribPrev).X),Vector2.UnitX);float rw=3f*(1f-u);
                ribL.Add(c-perp*rw);ribR.Add(c+perp*rw);ribPrev=c;
            }
            DrawSectionStrip(ribL,ribR,rib);

            // Arm 2: exact 16-pair bowed mesh and 3..5 px half-width.
            var arm2L=new List<Vector2>(16);var arm2R=new List<Vector2>(16);Vector2 localPrev=-Vector2.UnitY;
            for(int j=0;j<16;j++)
            {
                float u=j/15f;float x=(-4f*u*u+4f*u)*-6.5f*(mirrored?-1f:1f);float ww=3f+MathF.Abs(MathF.Sin(u*10f)*2f);Vector2 c=new Vector2(x,u*15f);
                Vector2 tang=SafeNormalize(c-localPrev,Vector2.UnitY),perp=new Vector2(-tang.Y,tang.X);
                arm2L.Add(drawJ1+GPRotateRW(c-perp*ww,ang2));arm2R.Add(drawJ1+GPRotateRW(c+perp*ww,ang2));localPrev=c;
            }
            DrawSectionStrip(arm2L,arm2R,dc);
            DrawFutileSprite(cl,"Circle20",drawJ1,.4f,.4f,0f,dc,.5f,.5f,cx,cy,W,H);
            DrawFutileSprite(cl,"Circle20",drawJ2,.4f,.4f,0f,dc,.5f,.5f,cx,cy,W,H);

            // Arm 3: exact source widths and the source's -18 degree local rotation.
            var arm3L=new List<Vector2>(32);var arm3R=new List<Vector2>(32);
            for(int j=0;j<32;j++)
            {
                float u=j/31f;
                float curve=(4f*u*u-4f*u+1f)*80f*TriWave(u*1.6f);
                float b3=Lerp(4f,8f,u),m=Math.Max(Lerp(7f,0f,u),b3);
                float pp=Math.Clamp(TriWave(u*2f)*5f,0f,1f),root=MathF.Sqrt(Math.Max(0f,-pp*pp+2f*pp));float ww=m*root;
                float ff=u*13.5f,spur=MathF.Pow(ff-MathF.Floor(ff),3f)*Lerp(.2f,1f,u)*10f;
                float pn=GPPseudoNoise(u*5f,0f)*Math.Clamp(TriWave(u*2f)*5f,0f,1f)*10f;
                float micro=MathF.Abs(GPPseudoNoise(u*30f,30f))*3.5f;float yy=Lerp(-ww,140f+ww,u);
                Vector2 lv=new Vector2(curve+pn-ww-micro,yy),rv=new Vector2(curve+pn+ww+spur,yy);
                lv=GPRotateRW(lv,-18f);rv=GPRotateRW(rv,-18f);
                if(mirrored){lv.X=-lv.X;rv.X=-rv.X;}
                arm3L.Add(drawJ2+GPRotateRW(lv,ang3));arm3R.Add(drawJ2+GPRotateRW(rv,ang3));
            }
            DrawSectionStrip(arm3L,arm3R,dc);

            // Exact arm goo groups: 24 around the wrist and 24 trailing backward along Arm3.
            uint ar=1u;Vector2 armDir=GPDegToVec(ang3),armSide=new Vector2(-armDir.Y,armDir.X);
            for(int i=0;i<48;i++)
            {
                Vector2 off;
                if(i<24)
                {
                    float ga=GP01(ref ar)*MathF.PI*2f,gd=MathF.Sqrt(GP01(ref ar))*8f;
                    off=armSide*(MathF.Cos(ga)*gd)+armDir*(MathF.Sin(ga)*gd);
                }
                else
                {
                    float u=GP01(ref ar),y=Lerp(0f,140f/-3f,u),x=Lerp(-8f,8f,GP01(ref ar))*(1f-u)*(1f-u)+u*-20f*(mirrored?-1f:1f);
                    off=armSide*x+armDir*y;
                }
                float sc=Lerp(1f,1.5f,GP01(ref ar));
                DrawFutileSprite(cl,$"RootBall{i%6}",drawJ3+off,sc,sc,0f,dc,.5f,.7f,cx,cy,W,H);
            }

            // Do not add a made-up neck mesh. Vanilla overlaps the Cicada5body with the end of Arm3
            // through anchorX=.1, handScale=1.25 and a -7 px body offset.
            const float handScale=1.25f;Vector2 bodyPos=drawJ3-armDir*7f;float handAng=RwVecToDeg(armDir);
            DrawFutileSprite(cl,"Cicada5body",bodyPos,handScale,(mirrored?-1f:1f)*handScale,handAng-90f,dc,.1f,.5f,cx,cy,W,H);
            Vector2 fingerPos=bodyPos+armDir*(41f*handScale)+new Vector2(-armDir.Y,armDir.X)*(-(mirrored?-1f:1f)*6f*handScale);
            DrawFutileSprite(cl,"SpiderLeg1B",fingerPos,(mirrored?-1f:1f)*handScale,handScale,handAng,dc,.5f,.05f,cx,cy,W,H);
            DrawFutileSprite(cl,"SpiderLeg2B",fingerPos,(mirrored?-1f:1f)*handScale,handScale,handAng,dc,.5f,.05f,cx,cy,W,H);
            return true;
        }
        if(t.Equals("PearlReader",StringComparison.OrdinalIgnoreCase))
        {
            // Watcher.PearlReader source-parity pass. Important: ResizableObjectData.handlePos is
            // the HOLOGRAM PROJECTION offset, not the arm target. The machine itself snaps to the
            // middle of the placed tile and the claw rests at pos + up*25 until it detects a pearl.
            Vector2 projectionOffset=o.HasPrimaryHandle?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",0),FieldFloat(o,"handlePos.y",100));
            Vector2 basep=GPReaderBase(o.Pos),projectionPos=basep+projectionOffset,dock=basep+Vector2.UnitY*25f,dockDir=basep+Vector2.UnitY*100f;
            var rs=GPGetPearlReader(o);double ticks=(rs.Last<0?1.0/40.0:Math.Max(0,now-rs.Last))*40.0+rs.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);rs.Carry=(float)(ticks-Math.Floor(ticks));rs.Last=now;
            for(int k=0;k<steps;k++)GPReaderStep(doc,state,rs,basep,projectionPos,now);
            float ts=Math.Clamp(rs.Carry,0f,1f),armNow=rs.ArmMax<=0?0f:Math.Clamp(rs.Arm/(float)rs.ArmMax,0f,1f),fArm=Lerp(rs.LastArmExtended,armNow,ts);
            Vector2 claw=Vector2.Lerp(rs.LastClawPos,rs.ClawPos,ts),B=Vector2.Lerp(rs.LastTargetPos,rs.TargetPos,ts),BDir=Vector2.Lerp(rs.LastTargetDir,rs.TargetDir,ts);
            Vector2 deriv=SafeNormalize(GPBezierDerivative(dock,dockDir,B,B+BDir,fArm),Vector2.UnitY);float clawDeg=RwVecToDeg(deriv);

            // ApplyPalette exactly: base color multiplied by max(skyColor,.5), then color1/color2.
            Vector4 palBlack=PalettePixel(pal,2,7),sky=PalettePixel(pal,0,7);palBlack.W=1;sky.W=1;
            Vector4 machine=new Vector4(.244f*MathF.Max(sky.X,.5f),.341f*MathF.Max(sky.Y,.5f),.42f*MathF.Max(sky.Z,.5f),1f);
            Vector4 color1=Vector4.Lerp(machine,palBlack,.4f),color2=Vector4.Lerp(machine,palBlack,.9f);color2.W=.3f;Vector4 armColor=machine;
            Vector4 saturatedGold=new(1.058f,.73f,.368f,1f),rippleGold=new(.355f,.31f,.87f,1f);
            Vector4 status=rs.StatusInitialized?rs.StatusColor:Vector4.Zero;

            void LocalQuad(Vector2 a,Vector2 b,Vector2 c,Vector2 d,Vector4 col)
            {
                var vv=new List<ColorVertex>(4);var ii=new List<ushort>(6);AddQuad(vv,ii,basep+a*2f,basep+b*2f,basep+c*2f,basep+d*2f,col,cx,cy,W,H);DrawShapes(cl,vv,ii);
            }
            void DrawClawSprite()=>DrawFutileSprite(cl,"mouseHeadUp",claw,1f,1f,clawDeg,machine,.5f,.9f,cx,cy,W,H);

            // At f==0 DrawSprites moves the claw behind body; once extended it is moved in front of the arm.
            if(fArm<=.0001f)DrawClawSprite();

            // sprite[0] body: TriangleMesh GridTriangles(2,1), scale=2, exact six vertices.
            LocalQuad(new(-25,-8),new(-25,3),new(-16,8),new(-16,-8),color1);
            LocalQuad(new(-16,-8),new(-16,8),new(16,8),new(16,-8),color1);
            // sprite[7] panel highlight, then sprite[3] panel, matching AddToContainer order.
            LocalQuad(new(-25,3),new(-16,8),new(-2,8),new(-6.8f,3),machine);
            LocalQuad(new(-20.24f,4),new(-15,7),new(-5,7),new(-8,4),color1);

            // sprite[8] progress bar. Width is currentContent.life.normalized * 10, then mesh scale=2.
            float prog=Lerp(rs.LastProgressBar,rs.ProgressBar,ts),num=prog*10f;Vector4 barCol=saturatedGold*rs.RayFade*.75f;barCol.W=rs.RayFade*.75f;
            if(num>.001f)LocalQuad(new(-16.25f,4),new(-16.5f,5.57f),new(num-16.25f,4),new(num-16.5f,5.57f),barCol);
            DrawFutileSprite(cl,"Futile_White",basep+new Vector2(-29f,13f),.2f,.2f,0f,status,.5f,.5f,cx,cy,W,H);

            // sprite[6] windowArm: exact local vertices + UV animation y = armExtended * -0.5.
            {
                float y=fArm*-.5f;Vector2[] lp={new(-4,0),new(-4,4),new(8,0),new(8,4),new(12,0),new(12,4)};Vector2[] uv={new(0,y),new(1,y),new(0,.1f+y),new(1,.1f+y),new(0,.3f+y),new(1,.3f+y)};
                Vector4 wc=Vector4.Lerp(machine,palBlack,.5f);var vv=new List<Pass3Vertex>(6);for(int i=0;i<6;i++){Vector2 wp=basep+lp[i]*2f;vv.Add(P3V(wp,uv[i],wc,wp/20f,cx,cy,W,H));}var ii=new List<ushort>{0,1,3,0,3,2,2,3,5,2,5,4};DrawPass3Mesh(cl,vv,ii,48,extraWhiteView,(float)(atm?.ShaderRainTime??now),Vector4.Zero,false,W,H);
            }
            // sprite[5] translucent window, scale=2.
            LocalQuad(new(-4,0),new(-4,4),new(14,4),new(14,0),color2);

            // sprite[2] MakeLongMesh(20,false,false). Futile creates 80 vertices = 40 left/right pairs
            // along the exact cubic Bezier, width=5, with f2=max(index/(verts-2)+fArm-1,0).
            {
                const int pairCount=40;var vv=new List<Pass3Vertex>(pairCount*2);var ii=new List<ushort>((pairCount-1)*6);Vector4 ac=armColor;ac.W=Math.Clamp(rs.Distance,0f,1f);
                for(int j=0;j<pairCount;j++)
                {
                    // MakeLongMesh(20,false,false) creates 80 vertices = 40 left/right pairs.
                    // UV.y and DrawSprites' f2 both advance by 1/39, not by 1/19.
                    float u=j/(float)(pairCount-1),f2=MathF.Max(0f,u+fArm-1f);Vector2 q=GPBezier(dock+Vector2.UnitY*-10f,dockDir,B,B+BDir,f2);Vector2 dd=SafeNormalize(GPBezierDerivative(dock+Vector2.UnitY*-10f,dockDir,B,B+BDir,f2),Vector2.UnitY),perp=new(-dd.Y,dd.X);perp*=5f;
                    vv.Add(P3V(q+perp,new Vector2(0,u),ac,q/20f,cx,cy,W,H));vv.Add(P3V(q-perp,new Vector2(1,u),ac,q/20f,cx,cy,W,H));if(j<pairCount-1){ushort z=(ushort)(j*2);ii.Add(z);ii.Add((ushort)(z+1));ii.Add((ushort)(z+2));ii.Add((ushort)(z+1));ii.Add((ushort)(z+3));ii.Add((ushort)(z+2));}
                }
                DrawPass3Mesh(cl,vv,ii,48,extraWhiteView,(float)(atm?.ShaderRainTime??now),Vector4.Zero,false,W,H);
            }
            if(fArm>.0001f)DrawClawSprite();

            // sprite[4] PearlReaderHolder lives in GrabShaders. It only becomes visible as clawClosed
            // lerps toward 1 while the reader is carrying a pearl.
            float close=Lerp(rs.LastClawClosed,rs.ClawClosed,ts);if(close>.002f)DrawPass3Quad(cl,claw,32f,32f,clawDeg,new Vector4(0,0,0,close),49,extraWhiteView,(float)(atm?.ShaderRainTime??now),Vector4.Zero,cx,cy,W,H,false,grabOverride:activeCameraBindings?.GrabView);

            // Projection rays are created only while ProjectingPearl. PearlContent itself is data-driven
            // from external pearls/*.txt files; when those files are not available to standalone preview,
            // retain its source 100x100 default footprint and the exact 20-ray topology/fade envelope.
            if(rs.ProjectionInProgress)
            {
                GPReaderContentInfo active=rs.ActiveInfo;bool calibration=rs.ProjectLife<=rs.CalibrationMax;int phase=calibration?rs.ProjectLife:rs.ProjectLife-rs.CalibrationMax;int phaseMax=Math.Max(1,calibration?rs.CalibrationMax:rs.ContentMax);float phase01=Math.Clamp(phase/(float)phaseMax,0f,1f),rain=(float)(atm?.ShaderRainTime??now);
                Vector4 rayTint=saturatedGold;float tintWeight=0f;Vector3 tintSum=Vector3.Zero;
                TextureView pearlGrab=null;
                if(active!=null)
                {
                    foreach(var el in active.Elements)
                    {
                        GPReaderEvalElement(el,active,phase01,phase,out _,out _,out _,out Vector4 ec,out float lev,out _,out _);if(lev>.001f){tintSum+=new Vector3(ec.X,ec.Y,ec.Z)*lev;tintWeight+=lev;}
                    }
                    if(tintWeight>1e-5f){Vector3 av=tintSum/tintWeight;rayTint=new Vector4(av,1f);}
                    // Recreate MaskMaker's actual two-stage PearlReader pipeline: first compose all
                    // PearlContent masks into a dedicated _PearlReaderGrab render target, then run
                    // PearlReaderProjection/Glow/Ray against that composed texture.
                    var prt=EnsurePearlReaderGrabTarget(W,H);if(prt?.Framebuffer!=null)
                    {
                        cl.SetFramebuffer(prt.Framebuffer);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,0));
                        foreach(var el in active.Elements)GPReaderDrawProjectedElement(cl,el,active,phase01,phase,projectionPos,1f,rain,cx,cy,W,H,true);
                        pearlGrab=prt.View;if(activeOutputFramebuffer!=null)cl.SetFramebuffer(activeOutputFramebuffer);
                    }
                    if(pearlGrab!=null)
                    {
                        GPReaderDrawProjectionComposite(cl,active,projectionPos,rs.RayFade,rain,cx,cy,W,H,pearlGrab);
                        if(!active.DebugMode&&!active.NoGlow)
                        {
                            float sx=(projectionPos.X-cx)/Math.Max(1f,W),sy=(projectionPos.Y-cy)/Math.Max(1f,H),sr=Math.Max(active.RawSize.X/Math.Max(1f,W),active.RawSize.Y/Math.Max(1f,H));Vector4 gc=new(sx,sy,sr,rs.RayFade);
                            DrawPass3Quad(cl,projectionPos,active.RawSize.X*1.5f,active.RawSize.Y*1.5f,0f,gc,51,pearlGrab,rain,Vector4.Zero,cx,cy,W,H,true);
                        }
                    }
                    else
                    {
                        // Conservative fallback if the offscreen target could not be allocated.
                        foreach(var el in active.Elements)GPReaderDrawProjectedElement(cl,el,active,phase01,phase,projectionPos,rs.RayFade,rain,cx,cy,W,H,false);
                    }
                }
                for(int i=0;i<rs.RayPos.Length;i++)
                {
                    Vector2 rp=Vector2.Lerp(rs.LastRayPos[i],rs.RayPos[i],ts),d=rp-claw;float len=d.Length();if(len<1f)continue;float ang=RwVecToDeg(SafeNormalize(d,Vector2.UnitY));
                    if(pearlGrab!=null){Vector4 rc=new((rp.X-cx)/Math.Max(1f,W),(rp.Y-cy)/Math.Max(1f,H),0f,rs.RayFade*.25f);DrawPass3Quad(cl,claw,16f,len,ang,rc,50,pearlGrab,rain,Vector4.Zero,cx,cy,W,H,true,.5f,0f);}else{Vector4 rc=new(rayTint.X,rayTint.Y,rayTint.Z,rs.RayFade*.25f);DrawPass3Quad(cl,claw,16f,len,ang,rc,50,extraWhiteView,rain,Vector4.Zero,cx,cy,W,H,true,.5f,0f);}
                }
            }
            return true;
        }
        return false;
    }


    private static float TriWave(float x){x=x-MathF.Floor(x);return x<.5f?x*2f:(1f-x)*2f;}
    private static float GPPseudoNoise(float x,float y){float v=MathF.Sin(x*12.9898f+y*78.233f)*43758.5453f;return MathF.Abs(v-MathF.Floor(v));}
    private static float CustomMod360(float a){a%=360f;if(a<0)a+=360f;return a;}
}
