using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 Objects > Tutorial runtime source-port.
// Drawable runtime in this category is CollectToken + CollectToken.TokenStalk.
// SuperJumpInstruction / ScavTradeInstruction / ReliableIggyDirection are player/session/Overseer
// controllers with no IDrawable; ProjectedImagePosition is an OverseerImage marker only.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class TutorialSpark
    {
        public Vector2 Pos,LastPos,LastLastPos,Vel;
        public float Dir,Life=1,LifeTime;
        public Vector4 Color;
        public bool UnderWater;
    }

    private sealed class TutorialStalkState
    {
        public Vector2 HoverPos,BasePos,MainDir,ArmPos,LastArmPos,ArmVel,ArmGetToPos,Head,LastHead,HeadVel,HeadDir,LastHeadDir;
        public float Flip,HeadDist=15,ArmLength,CoordLength,CoordSeg=3,KeepDistance,SinCounter,LastSinCounter,LampPower,LastLampPower;
        public Vector2[,] Coord= new Vector2[1,3];
        public float[,] CurveLerps=new float[2,5];
        public Vector4 LampColor,LampOffColor;
        public bool ForceSatellite,WhiteHead;
        public int SataFlasherLight;
        public bool SataVisible;
    }

    private sealed class TutorialTokenState
    {
        public int Sig;
        public Vector2 Pos,LastPos,Vel,HoverPos;
        public float SinCounter,SinCounter2,Expand,LastExpand,Glitch,LastGlitch,GeneralGlitch,Power,LastPower;
        public bool Contract,PoweredOn,Locked,UnderWater,UnderWaterInitialized,Blue,Green,White,Red,Dev;
        public string TokenString="";
        public int LockdownCounter;
        public readonly Vector2[] Trail=new Vector2[5];
        public readonly Vector2[,] Lines=new Vector2[4,4];
        public readonly List<TutorialSpark> Sparks=new();
        public TutorialStalkState Stalk;
        public double LastTime=-1,Carry;
        public uint Rng=1;
    }

    private sealed class TutorialDeadStalkState
    {
        public int Sig;
        public TutorialStalkState Stalk;
        public double LastTime=-1,Carry;
        public uint Rng=1;
    }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,TutorialTokenState> tutorialTokens=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,TutorialDeadStalkState> tutorialDeadStalks=new();

    private void InitTutorialRuntime(OutputDescription output) { }
    private void BeginTutorialFrame() { }
    private void DisposeTutorialRuntime(){tutorialTokens.Clear();tutorialDeadStalks.Clear();}

    private static bool IsTutorialTokenType(string type)
        => type!=null&&(type.Equals("BlueToken",StringComparison.OrdinalIgnoreCase)||type.Equals("GoldToken",StringComparison.OrdinalIgnoreCase)||type.Equals("GreenToken",StringComparison.OrdinalIgnoreCase)||type.Equals("WhiteToken",StringComparison.OrdinalIgnoreCase)||type.Equals("RedToken",StringComparison.OrdinalIgnoreCase)||type.Equals("DevToken",StringComparison.OrdinalIgnoreCase));
    private static bool IsTutorialVisualType(string type)=>IsTutorialTokenType(type)||string.Equals(type,"DeadTokenStalk",StringComparison.OrdinalIgnoreCase);

    private static void TutorialAtlasNamesForType(IntegratedDevToolsState.ObjectInstance o,HashSet<string> wanted)
    {
        if(o==null||wanted==null||!IsTutorialVisualType(o.Type))return;
        wanted.Add("Circle20");wanted.Add("JetFishEyeA");wanted.Add("tinyStar");wanted.Add("pixel");wanted.Add("Futile_White");
        if(o.Type.Equals("WhiteToken",StringComparison.OrdinalIgnoreCase))wanted.Add("MiniSatellite");
    }

    private static int TutorialSig(IntegratedDevToolsState.ObjectInstance o)
    {
        unchecked
        {
            int h=17;h=h*31+(o?.Type?.GetHashCode(StringComparison.OrdinalIgnoreCase)??0);h=h*31+(o?.Pos.GetHashCode()??0);h=h*31+(o?.Handle.GetHashCode()??0);h=h*31+(o?.RawData?.GetHashCode()??0);return h;
        }
    }

    private static float TLerpTick(float from,float to,float lerp,float tick)
    {
        float n=Lerp(from,to,lerp);return n>=to?Math.Max(n-tick,to):Math.Min(n+tick,to);
    }
    private static float TSCurve(float x,float k)
    {
        x=x*2-1;if(x<0){x=MathF.Abs(1+x);return k*x/(k-x+1)*.5f;}k=-1-k;return .5f+k*x/(k-x+1)*.5f;
    }
    private static Vector2 TDir(Vector2 a,Vector2 b){Vector2 d=b-a;return d.LengthSquared()>.000001f?Vector2.Normalize(d):Vector2.UnitY;}
    private static Vector2 TClampMag(Vector2 v,float m){float l=v.Length();return l>m&&l>0?v*(m/l):v;}
    private static Vector2 TMoveTowards(Vector2 a,Vector2 b,float d){Vector2 q=b-a;float l=q.Length();return l<=d||l==0?b:a+q/l*d;}
    private static Vector2 TSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=SafeNormalize(a,Vector2.UnitY);b=SafeNormalize(b,Vector2.UnitY);float aa=MathF.Atan2(a.Y,a.X),bb=MathF.Atan2(b.Y,b.X),d=bb-aa;while(d>MathF.PI)d-=2*MathF.PI;while(d<-MathF.PI)d+=2*MathF.PI;float z=aa+d*t;return new Vector2(MathF.Cos(z),MathF.Sin(z));
    }
    private static Vector2 TInverseKinematic(Vector2 va,Vector2 vc,float A,float B,float flip)
    {
        float dist=Math.Max(.0001f,Vector2.Distance(va,vc));float c=Math.Clamp((dist*dist+A*A-B*B)/(2*dist*Math.Max(.0001f,A)),.2f,.98f);float add=MathF.Acos(c)*(flip*180f/MathF.PI);return va+DegVec(RwVecToDeg(vc-va)+add)*A;
    }
    private static Vector2 TBezier(Vector2 a,Vector2 ca,Vector2 b,Vector2 cb,float t)=>Cubic(a,ca,b,cb,t);
    private static float TInv(float a,float b,float v)=>InverseLerp(a,b,v);
    private static float TPowSignedSin(float x){float f=MathF.Sin(x);return MathF.Sqrt(MathF.Abs(f))*MathF.Sign(f);}
    private static bool IsTutorialBroadcastChatlog(string id)
    {
        if(string.IsNullOrEmpty(id)||!id.StartsWith("Chatlog_Broadcast",StringComparison.Ordinal))return false;
        return int.TryParse(id.AsSpan("Chatlog_Broadcast".Length),NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)&&n>=0&&n<=19;
    }

    private static Vector4 TutorialGold=>new(.529f,.365f,.184f,1);
    private static Vector4 TutorialAntiGold=>Hsl(.5861111f,.65f,.53f);
    private static Vector4 TutorialGreen=>Hsl(.322222f,.65f,.53f);
    private static Vector4 TutorialWhite=>Hsl(0,0,.53f);
    private static Vector4 TutorialRed=>Hsl(0,1,.5f);
    private static Vector4 TutorialDev=>Hsl(.82f,1,.47f);

    private static Vector4 TutorialTokenColor(TutorialTokenState s)
    {
        if(s.Red)return TutorialRed;if(s.Green)return TutorialGreen;if(s.White)return TutorialWhite;if(!s.Blue)return TutorialGold;return s.Dev?TutorialDev:TutorialAntiGold;
    }
    private static Vector4 TutorialGoldCol(TutorialTokenState s,float g)
    {
        Vector4 t=TutorialTokenColor(s);if(s.Blue||s.Green||s.Red||s.Dev)return Lerp(t,Vector4.One,.4f+.4f*Math.Max(s.Contract ? .5f : s.Expand*.5f,MathF.Sqrt(Math.Max(0,g))));return Lerp(t,Vector4.One,MathF.Sqrt(TInv(.5f,1,g)));
    }

    private TutorialStalkState CreateTutorialStalk(Vector2 hover,Vector2 basePos,bool active,bool blue,bool white,bool forceSatellite,ref uint rng)
    {
        var s=new TutorialStalkState{HoverPos=hover,BasePos=basePos,WhiteHead=white,ForceSatellite=forceSatellite,LampPower=active?1:0,LastLampPower=active?1:0};
        uint rr=unchecked((uint)((int)(hover.X*10)+(int)(hover.Y*10)))|1u;
        for(int i=0;i<2;i++){s.CurveLerps[i,0]=1;s.CurveLerps[i,1]=1;}
        s.CurveLerps[0,3]=Next01(ref rr)*360f;s.CurveLerps[1,3]=Lerp(10,20,Next01(ref rr));s.Flip=Next01(ref rr)<.5f?-1:1;
        s.MainDir=TDir(basePos,hover);float dist=Vector2.Distance(basePos,hover);s.CoordLength=dist*.6f;int count=Math.Max(1,(int)(s.CoordLength/s.CoordSeg));s.Coord=new Vector2[count,3];s.ArmLength=dist/2;s.ArmPos=basePos+s.MainDir*s.ArmLength;s.LastArmPos=s.ArmPos;s.ArmGetToPos=s.ArmPos;for(int i=0;i<count;i++){s.Coord[i,0]=s.ArmPos;s.Coord[i,1]=s.ArmPos;}s.Head=hover-s.MainDir*s.HeadDist;s.LastHead=s.Head;s.HeadDir=TDir(s.Head,hover);s.LastHeadDir=s.HeadDir;
        s.LampColor=blue?Lerp(TutorialAntiGold,Vector4.One,.4f):Lerp(TutorialGold,Vector4.One,.5f);rng^=rr;return s;
    }

    private TutorialTokenState GetTutorialToken(IntegratedDevToolsState.ObjectInstance o,double now)
    {
        int sig=TutorialSig(o);if(tutorialTokens.TryGetValue(o,out var s)&&s.Sig==sig)return s;
        bool blue=FieldBool(o,"isBlue",o.Type.Equals("BlueToken",StringComparison.OrdinalIgnoreCase));bool green=FieldBool(o,"isGreen",o.Type.Equals("GreenToken",StringComparison.OrdinalIgnoreCase));bool white=FieldBool(o,"isWhite",o.Type.Equals("WhiteToken",StringComparison.OrdinalIgnoreCase));bool red=FieldBool(o,"isRed",o.Type.Equals("RedToken",StringComparison.OrdinalIgnoreCase));bool dev=FieldBool(o,"isDev",o.Type.Equals("DevToken",StringComparison.OrdinalIgnoreCase));
        uint r=unchecked((uint)HashCode.Combine(o.Type,String.Format(CultureInfo.InvariantCulture,"{0:R},{1:R}",o.Pos.X,o.Pos.Y)))|1u;
        s=new TutorialTokenState{Sig=sig,Pos=o.Pos,LastPos=o.Pos,HoverPos=o.Pos,Blue=blue,Green=green,White=white,Red=red,Dev=dev,TokenString=FieldString(o,"tokenString",""),Rng=r,LastTime=now,Power=0,LastPower=0};for(int i=0;i<5;i++)s.Trail[i]=o.Pos;Vector2[] offs={new(-7,0),new(0,11),new(7,0),new(0,-11)};for(int i=0;i<4;i++){s.Lines[i,0]=o.Pos;s.Lines[i,1]=o.Pos;s.Lines[i,2]=offs[i];}s.Stalk=CreateTutorialStalk(o.Pos,o.Pos+o.Handle,true,blue,white,false,ref s.Rng);tutorialTokens[o]=s;return s;
    }
    private TutorialDeadStalkState GetTutorialDeadStalk(IntegratedDevToolsState.ObjectInstance o,double now)
    {
        int sig=TutorialSig(o);if(tutorialDeadStalks.TryGetValue(o,out var s)&&s.Sig==sig)return s;uint r=unchecked((uint)HashCode.Combine(o.Type,o.Pos,o.Handle))|1u;s=new TutorialDeadStalkState{Sig=sig,Rng=r,LastTime=now};s.Stalk=CreateTutorialStalk(o.Pos,o.Pos+o.Handle,false,false,false,false,ref s.Rng);tutorialDeadStalks[o]=s;return s;
    }

    private static void TNewCurve(TutorialStalkState s,int c,float to,float speed)
    {
        if(s.CurveLerps[c,0]<1||s.CurveLerps[c,1]<1)return;s.CurveLerps[c,2]=s.CurveLerps[c,3];s.CurveLerps[c,3]=to;float d=MathF.Abs(s.CurveLerps[c,2]-s.CurveLerps[c,3]);s.CurveLerps[c,4]=d<.00001f?1:speed/d;s.CurveLerps[c,0]=s.CurveLerps[c,1]=0;
    }
    private static float TCurve(TutorialStalkState s,int c,float k,float ts)=>Lerp(s.CurveLerps[c,2],s.CurveLerps[c,3],TSCurve(Lerp(s.CurveLerps[c,1],s.CurveLerps[c,0],ts),k));

    // Literal DDA from SharedPhysics.RayTraceTilesForTerrain(Room, Vector2, Vector2).
    private static bool TutorialRayClear(LevelDocument doc,Vector2 a,Vector2 b)
    {
        if(doc==null)return true;
        float f1=a.X/20f,f2=a.Y/20f,f3=b.X/20f,f4=b.Y/20f,num1=MathF.Abs(f3-f1),num2=MathF.Abs(f4-f2);
        int x=(int)MathF.Floor(f1),y=(int)MathF.Floor(f2),count=1,sx,sy;
        float invX=num1==0?float.PositiveInfinity:1f/num1,invY=num2==0?float.PositiveInfinity:1f/num2,nextX,nextY;
        if(num1==0){sx=0;nextX=invX;}else if(f3>f1){sx=1;count+=(int)MathF.Floor(f3)-x;nextX=((int)MathF.Floor(f1)+1-f1)*invX;}else{sx=-1;count+=x-(int)MathF.Floor(f3);nextX=(f1-MathF.Floor(f1))*invX;}
        if(num2==0){sy=0;nextY=invY;}else if(f4>f2){sy=1;count+=(int)MathF.Floor(f4)-y;nextY=((int)MathF.Floor(f2)+1-f2)*invY;}else{sy=-1;count+=y-(int)MathF.Floor(f4);nextY=(f2-MathF.Floor(f2))*invY;}
        while(count-->0){if(TileAnySolid(doc,x,y))return false;if(nextY<nextX){y+=sy;nextY+=invY;}else{x+=sx;nextX+=invX;}}return true;
    }

    // Source port of SharedPhysics.HorizontalCollision -> VerticalCollision used by TokenStalk
    // (rad=2, goThroughFloors=true), including Watcher TerrainManager SnapToTerrain response.
    private static void TutorialCollidePoint(LevelDocument doc,Vector2 last,ref Vector2 p,ref Vector2 v,float rad)
    {
        if(doc==null)return;int lastTX=(int)MathF.Floor(last.X/20f),lastTY=(int)MathF.Floor(last.Y/20f);bool lastSolid=TileAnySolid(doc,lastTX,lastTY);
        // HorizontalCollision is called first in CollectToken.TokenStalk.Update.
        if(v.X>0f){int x1=(int)MathF.Floor((p.X+rad+.01f)/20f),x2=(int)MathF.Floor((last.X+rad)/20f),y1=(int)MathF.Floor((p.Y+rad-1f)/20f),y2=(int)MathF.Floor((p.Y-rad+1f)/20f);bool hit=false;for(int x=x2;x<=x1&&!hit;x++)for(int y=y2;y<=y1&&!hit;y++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x-1,y)&&(lastTX<x||lastSolid)){p.X=x*20f-rad;v.X=0f;hit=true;}}
        else if(v.X<0f){int x1=(int)MathF.Floor((p.X-rad-.01f)/20f),x2=(int)MathF.Floor((last.X-rad)/20f),y1=(int)MathF.Floor((p.Y+rad-1f)/20f),y2=(int)MathF.Floor((p.Y-rad+1f)/20f);bool hit=false;for(int x=x2;x>=x1&&!hit;x--)for(int y=y2;y<=y1&&!hit;y++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x+1,y)&&(lastTX>x||lastSolid)){p.X=(x+1)*20f+rad;v.X=0f;hit=true;}}

        bool terrainSnap=false;Vector2 normal=Vector2.Zero,snap;
        if(RainWorldTerrainRuntime.TrySnapToTerrain(doc,p,rad,out snap,out normal,last,false)){terrainSnap=true;p=snap;}
        if(v.Y>0f){int y1=(int)MathF.Floor((p.Y+rad+.01f)/20f),y2=(int)MathF.Floor((last.Y+rad)/20f),x1=(int)MathF.Floor((p.X-rad+1f)/20f),x2=(int)MathF.Floor((p.X+rad-1f)/20f);bool hit=false;for(int y=y2;y<=y1&&!hit;y++)for(int x=x1;x<=x2&&!hit;x++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x,y-1)&&(lastTY<y||lastSolid)){p.Y=y*20f-rad;v.Y=0f;hit=true;terrainSnap=false;}}
        else if(v.Y<0f){int y1=(int)MathF.Floor((p.Y-rad-.01f)/20f),y2=(int)MathF.Floor((last.Y-rad)/20f),x1=(int)MathF.Floor((p.X-rad+1f)/20f),x2=(int)MathF.Floor((p.X+rad-1f)/20f);bool hit=false;for(int y=y2;y>=y1&&!hit;y--)for(int x=x1;x<=x2&&!hit;x++)if(TileAnySolid(doc,x,y)&&!TileAnySolid(doc,x,y+1)&&(lastTY>y||lastSolid)){p.Y=(y+1)*20f+rad;v.Y=0f;hit=true;terrainSnap=false;}}
        if(terrainSnap){const float maxSlideNormalY=.70710677f;if(normal.Y<maxSlideNormalY){float dot=Vector2.Dot(v,normal);if(dot<0)v-=normal*dot;}else if(MathF.Abs(normal.Y)>.00001f){float mag=v.Length();v.Y=v.X*-normal.X/normal.Y;if(v.Length()>mag&&v.LengthSquared()>.000001f)v=Vector2.Normalize(v)*mag;}}
    }
    private static void TConnectCoord(TutorialStalkState s)
    {
        int n=s.Coord.GetLength(0);if(n<=0)return;Vector2 d=TDir(s.ArmPos,s.Coord[0,0])*(Vector2.Distance(s.ArmPos,s.Coord[0,0])-s.CoordSeg);s.Coord[0,2]-=d;s.Coord[0,0]-=d;
        for(int i=1;i<n;i++)if(Vector2.Distance(s.Coord[i-1,0],s.Coord[i,0])>=s.CoordSeg){d=TDir(s.Coord[i,0],s.Coord[i-1,0])*(Vector2.Distance(s.Coord[i-1,0],s.Coord[i,0])-s.CoordSeg);s.Coord[i,2]+=d*.5f;s.Coord[i,0]+=d*.5f;s.Coord[i-1,2]-=d*.5f;s.Coord[i-1,0]-=d*.5f;}d=TDir(s.Head,s.Coord[n-1,0])*(Vector2.Distance(s.Head,s.Coord[n-1,0])-s.CoordSeg);s.Coord[n-1,2]-=d;s.Coord[n-1,0]-=d;
    }

    private void StepTutorialStalk(LevelDocument doc,TutorialStalkState s,TutorialTokenState token,ref uint rng)
    {
        s.LastArmPos=s.ArmPos;s.ArmPos+=s.ArmVel;s.ArmPos=TMoveTowards(s.ArmPos,s.ArmGetToPos,(.8f+s.ArmLength/150f)/2);s.ArmVel*=.8f;s.ArmVel+=TClampMag(s.ArmGetToPos-s.ArmPos,4)/11;
        s.LastHead=s.Head;if(token!=null&&token.White&&IsTutorialBroadcastChatlog(token.TokenString))s.SataFlasherLight+=2;s.Head+=s.HeadVel;s.HeadVel*=.8f;s.LastLampPower=s.LampPower;s.LastSinCounter=s.SinCounter;s.SinCounter+=Next01(ref rng)*s.LampPower;s.LampPower=token==null?Math.Max(0,s.LampPower-1f/120f):TLerpTick(s.LampPower,1,.02f,1f/60f);
        if(Vector2.Distance(s.Head,s.ArmPos)>=s.CoordLength){Vector2 q=TDir(s.ArmPos,s.Head)*(Vector2.Distance(s.ArmPos,s.Head)-s.CoordLength)*.8f;s.HeadVel-=q;s.Head-=q;}
        s.HeadVel+=TSlerpDir(DegVec(TCurve(s,0,.5f,1)),Vector2.UnitY,.4f)*.4f;s.LastHeadDir=s.HeadDir;float alive=token==null?0:.25f+.75f*token.Power;Vector2 target=s.HoverPos;if(token!=null&&token.Expand==0&&!token.Contract)target=Vector2.Lerp(s.HoverPos,token.Pos,alive);Vector2 corr=TDir(target,s.Head)*(Vector2.Distance(target,s.Head)-s.HeadDist)*.8f;s.HeadVel-=corr;s.Head-=corr;s.HeadDir=TDir(s.Head,target);
        if(Next01(ref rng)<1f/Lerp(300,60,alive)){Vector2 B=s.BasePos+s.MainDir*(s.ArmLength*.7f)+RandomUnit(ref rng)*(Next01(ref rng)*s.ArmLength*Lerp(.1f,.3f,alive));if(TutorialRayClear(doc,s.ArmGetToPos,B))s.ArmGetToPos=B;TNewCurve(s,0,s.CurveLerps[0,3]+Lerp(-180,180,Next01(ref rng)),Lerp(1,2,alive));TNewCurve(s,1,Lerp(10,20,MathF.Pow(Next01(ref rng),.75f)),Lerp(.4f,.8f,alive));}
        s.HeadDist=TCurve(s,1,.5f,1);if(token!=null)s.KeepDistance=TLerpTick(s.KeepDistance,MathF.Sin(Math.Clamp(token.Glitch,0,1)*MathF.PI)*alive,3f/500f,alive/(s.KeepDistance<token.Glitch?40f:80f));s.HeadDist=Lerp(s.HeadDist,50,MathF.Sqrt(Math.Max(0,s.KeepDistance)));
        Vector2 elbow=TInverseKinematic(s.BasePos,s.ArmPos,s.ArmLength*.65f,s.ArmLength*.35f,s.Flip),curveDir=TDir(elbow,s.ArmPos);int n=s.Coord.GetLength(0);for(int i=0;i<n;i++){float f=TInv(-1,n,i);Vector2 ideal=TBezier(s.ArmPos,s.ArmPos+curveDir*(s.CoordLength*.5f),s.Head,s.Head-s.HeadDir*(s.CoordLength*.5f),f);s.Coord[i,1]=s.Coord[i,0];s.Coord[i,0]+=s.Coord[i,2];s.Coord[i,2]*=.8f;float pull=Lerp(0,.25f,MathF.Sin(f*MathF.PI));s.Coord[i,2]+=(ideal-s.Coord[i,0])*pull;s.Coord[i,0]+=(ideal-s.Coord[i,0])*pull;if(i>2){Vector2 dd=TDir(s.Coord[i-2,0],s.Coord[i,0]);s.Coord[i,2]+=dd;s.Coord[i-2,2]-=dd;}if(i>3){Vector2 dd=TDir(s.Coord[i-3,0],s.Coord[i,0])*.5f;s.Coord[i,2]+=dd;s.Coord[i-3,2]-=dd;}if(f<.5f)s.Coord[i,2]+=curveDir*(TInv(.5f,0,f)*TInv(5,0,i));else s.Coord[i,2]-=s.HeadDir*TInv(.5f,1,f);}TConnectCoord(s);TConnectCoord(s);for(int i=0;i<n;i++){Vector2 p=s.Coord[i,0],v=s.Coord[i,2];TutorialCollidePoint(doc,s.Coord[i,1],ref p,ref v,2);s.Coord[i,0]=p;s.Coord[i,2]=v;}for(int i=0;i<2;i++){s.CurveLerps[i,1]=s.CurveLerps[i,0];s.CurveLerps[i,0]=Math.Min(1,s.CurveLerps[i,0]+s.CurveLerps[i,4]);}
    }

    private void AddTutorialSpark(TutorialTokenState s,Vector2 pos,Vector2 vel,Vector4 color)
    {
        if(s.Sparks.Count>=96)s.Sparks.RemoveAt(0);s.Sparks.Add(new TutorialSpark{Pos=pos,LastPos=pos,LastLastPos=pos,Vel=vel,Color=color,UnderWater=s.UnderWater,LifeTime=Lerp(20,40,Next01(ref s.Rng)),Dir=RwVecToDeg(SafeNormalize(vel,Vector2.UnitY))});
    }
    private void StepTutorialSparks(TutorialTokenState s)
    {
        for(int i=s.Sparks.Count-1;i>=0;i--){var p=s.Sparks[i];p.LastLastPos=p.LastPos;p.LastPos=p.Pos;p.Pos+=p.Vel;p.Dir+=Lerp(-1,1,Next01(ref s.Rng))*50;p.Vel*=.8f;p.Vel+=DegVec(p.Dir)*.2f;p.Life-=1/Math.Max(1,p.LifeTime);if(p.Life<0)s.Sparks.RemoveAt(i);}
    }

    private void StepTutorialToken(LevelDocument doc,TutorialTokenState s,Vector2 viewer)
    {
        s.SinCounter+=Next01(ref s.Rng)*s.Power;s.SinCounter2+=(1+Lerp(-10,10,Next01(ref s.Rng))*s.Glitch)*s.Power;float num1=TPowSignedSin(s.SinCounter2/20);s.LastPos=s.Pos;for(int i=0;i<4;i++)s.Lines[i,1]=s.Lines[i,0];s.LastGlitch=s.Glitch;s.LastExpand=s.Expand;for(int i=s.Trail.Length-1;i>=1;i--)s.Trail[i]=s.Trail[i-1];s.Trail[0]=s.LastPos;s.LastPower=s.Power;s.Power=TLerpTick(s.Power,s.PoweredOn?1:0,.07f,.025f);s.Glitch=Math.Max(s.Glitch,1-s.Power);s.Pos+=s.Vel;
        for(int i=0;i<4;i++){if(s.Stalk!=null)s.Lines[i,0]+=s.Stalk.Head-s.Stalk.LastHead;if(MathF.Pow(Next01(ref s.Rng),.1f+s.Glitch*5)>s.Lines[i,3].X)s.Lines[i,0]=Vector2.Lerp(s.Lines[i,0],s.Pos+new Vector2(s.Lines[i,2].X*num1,s.Lines[i,2].Y),MathF.Pow(Next01(ref s.Rng),1+s.Lines[i,3].X*17));if(Next01(ref s.Rng)<MathF.Pow(Math.Max(0,s.Lines[i,3].X),.2f)&&Next01(ref s.Rng)<MathF.Pow(Math.Max(0,s.Glitch),.8f-.4f*s.Lines[i,3].X)){s.Lines[i,0]+=RandomUnit(ref s.Rng)*(17*s.Lines[i,3].X*s.Power);s.Lines[i,3].Y=Math.Max(s.Lines[i,3].Y,s.Glitch);}s.Lines[i,3].X=TLerpTick(s.Lines[i,3].X,s.Lines[i,3].Y,.01f,1f/30f);s.Lines[i,3].Y=Math.Max(0,s.Lines[i,3].Y-1f/70f);if(Next01(ref s.Rng)<1f/Lerp(210,20,s.Glitch))s.Lines[i,3].Y=Math.Max(s.Glitch,Next01(ref s.Rng)<.5f?s.GeneralGlitch:Next01(ref s.Rng));}
        s.Vel*=.995f;s.Vel+=TClampMag(s.HoverPos+new Vector2(0,MathF.Sin(s.SinCounter/15)*7)-s.Pos,15)/81;s.Vel+=RandomUnit(ref s.Rng)*(Next01(ref s.Rng)*Next01(ref s.Rng)*Lerp(.06f,.4f,s.Glitch));s.Pos+=RandomUnit(ref s.Rng)*(MathF.Pow(Next01(ref s.Rng),7-6*s.GeneralGlitch)*Lerp(.06f,1.2f,s.Glitch));
        // Editor preview has no StoryGameSession Player. Use the preview-camera center as the single
        // conscious viewer while preserving the vanilla distance thresholds/probabilities.
        s.GeneralGlitch=Math.Max(0,s.GeneralGlitch-1f/120f);if(Next01(ref s.Rng)<1f/370f)s.GeneralGlitch=Next01(ref s.Rng);float dh=Vector2.Distance(s.Pos,s.HoverPos);if(dh>=11)s.Pos+=TDir(s.HoverPos,s.Pos)*(11-dh)*.7f;float f2=MathF.Sin(Math.Clamp(s.Glitch,0,1)*MathF.PI);if(Next01(ref s.Rng)<.05f+.35f*MathF.Sqrt(Math.Max(0,f2))&&Next01(ref s.Rng)<s.Power)AddTutorialSpark(s,s.Pos+RandomUnit(ref s.Rng)*(6*s.Glitch),RandomUnit(ref s.Rng)*(Lerp(2,9,f2*f2)*Next01(ref s.Rng)),TutorialGoldCol(s,s.Glitch));s.Glitch=TLerpTick(s.Glitch,s.GeneralGlitch/2,.01f,1f/30f);if(Next01(ref s.Rng)<1f/Lerp(360,10,s.GeneralGlitch))s.Glitch=MathF.Pow(Next01(ref s.Rng),1-.85f*s.GeneralGlitch);
        float dist=Vector2.Distance(viewer,s.Pos),rad=s.Dev?2000:140;if(dist<rad){if(Vector2.Distance(s.Pos,s.HoverPos)<80)s.Pos+=TDir(s.Pos,viewer)*(Lerp(2.2f,0,MathF.Sqrt(TInv(40,rad,dist)))*Next01(ref s.Rng));if(Next01(ref s.Rng)<.05f&&Next01(ref s.Rng)<TInv(rad,40,dist))s.Glitch=Math.Max(s.Glitch,Next01(ref s.Rng)*.5f);}if(s.PoweredOn&&(s.Locked||(s.Expand==0&&!s.Contract&&Next01(ref s.Rng)<TInv(rad+160,rad+460,dist))))s.PoweredOn=false;else if(!s.PoweredOn&&!s.Locked&&Next01(ref s.Rng)<TInv(rad+60,rad-20,dist))s.PoweredOn=true;
        StepTutorialStalk(doc,s.Stalk,s,ref s.Rng);StepTutorialSparks(s);
    }

    private bool DrawTutorialPass3Sprite(CommandList cl,string elementName,Vector2 world,float scaleX,float scaleY,float rotationDeg,Vector4 color,float anchorX,float anchorY,float camX,float camY,int W,int H,float rain,int kind,bool liveGrab=false)
    {
        RainWorldFutileAtlasCache.Element e=null;TextureView view=null;float sourceW,sourceH,rectX,rectY,rectW,rectH;if(elementName.Equals("pixel",StringComparison.OrdinalIgnoreCase)||elementName.Equals("Futile_White",StringComparison.OrdinalIgnoreCase)){view=extraWhiteView;sourceW=sourceH=rectW=rectH=1;rectX=rectY=0;}else if(atlasCache.TryGetLoaded(elementName,out e)&&e?.View!=null){view=e.View;sourceW=e.SourceW;sourceH=e.SourceH;rectX=e.RectX;rectY=e.RectY;rectW=e.RectW;rectH=e.RectH;}else return false;if(view==null)return false;
        float tx=-anchorX*sourceW,ty=-anchorY*sourceH,lx=tx+rectX,ly=ty+(sourceH-rectY-rectH),a=-rotationDeg*MathF.PI/180f,cs=MathF.Cos(a),sn=MathF.Sin(a);Vector2 R(float x,float y){Vector2 q=new(x*scaleX,y*scaleY);return new Vector2(q.X*cs-q.Y*sn,q.X*sn+q.Y*cs)+world;}Vector2[] q={R(lx,ly+rectH),R(lx+rectW,ly+rectH),R(lx+rectW,ly),R(lx,ly)};float minX=float.MaxValue,minY=float.MaxValue,maxX=float.MinValue,maxY=float.MinValue;for(int i=0;i<4;i++){float sx=(q[i].X-camX)/Math.Max(1,W),sy=(q[i].Y-camY)/Math.Max(1,H);minX=Math.Min(minX,sx);minY=Math.Min(minY,sy);maxX=Math.Max(maxX,sx);maxY=Math.Max(maxY,sy);}var v=new List<Pass3Vertex>(4){P3V(q[0],new(0,1),color,q[0]/20f,camX,camY,W,H),P3V(q[1],new(1,1),color,q[1]/20f,camX,camY,W,H),P3V(q[2],new(1,0),color,q[2]/20f,camX,camY,W,H),P3V(q[3],new(0,0),color,q[3]/20f,camX,camY,W,H)};if(liveGrab)RefreshLiveGrab(cl);return DrawPass3Mesh(cl,v,new List<ushort>{0,1,2,0,2,3},kind,view,rain,new Vector4(minX,minY,maxX,maxY),false,W,H,grabOverride:liveGrab?activeCameraBindings?.GrabView:null);
    }

    private void DrawTutorialStalk(CommandList cl,TutorialStalkState s,TutorialTokenState token,Vector4 black,float ts,float camX,float camY,int W,int H,ref uint rng)
    {
        s.LampOffColor=Lerp(black,Vector4.One,.15f);Vector2 head=Vector2.Lerp(s.LastHead,s.Head,ts),headDir=TSlerpDir(s.LastHeadDir,s.HeadDir,ts),arm=Vector2.Lerp(s.LastArmPos,s.ArmPos,ts),elbow=TInverseKinematic(s.BasePos,arm,s.ArmLength*.65f,s.ArmLength*.35f,s.Flip);DrawFutileSprite(cl,"Circle20",s.BasePos,.5f,.7f,RwVecToDeg(s.MainDir),black,.5f,.5f,camX,camY,W,H);DrawWorldLine(cl,s.BasePos,elbow,4,black,camX,camY,W,H);DrawWorldLine(cl,elbow,arm,3,black,camX,camY,W,H);Vector2 c0=Vector2.Lerp(s.Coord[0,1],s.Coord[0,0],ts);float socketRot=RwVecToDeg(TSlerpDir(TDir(elbow,arm),TDir(arm,c0),.4f));DrawFutileSprite(cl,"pixel",arm,5,9,socketRot,black,.5f,.5f,camX,camY,W,H);Vector2 p1=Vector2.Lerp(s.BasePos,elbow,.3f),p2=Vector2.Lerp(elbow,arm,.4f);DrawFutileSprite(cl,"pixel",p1,1.5f,s.ArmLength*.6f,RwVecToDeg(p2-p1),black,.5f,0,camX,camY,W,H);DrawFutileSprite(cl,"pixel",p2,3,8,RwVecToDeg(p2-p1),black,.5f,.5f,camX,camY,W,H);Vector2 lampPos=p1+TDir(s.BasePos,elbow)*(s.ArmLength*.1f+2);DrawFutileSprite(cl,"pixel",lampPos,6,8,RwVecToDeg(elbow-s.BasePos),black,.5f,.5f,camX,camY,W,H);float lp=Lerp(s.LastLampPower,s.LampPower,ts)*MathF.Sqrt(Next01(ref rng))*(.5f+.5f*MathF.Sin(Lerp(s.LastSinCounter,s.SinCounter,ts)/6));Vector4 lamp=Lerp(s.LampOffColor,s.LampColor,lp);DrawFutileSprite(cl,"tinyStar",lampPos,1,1,0,lamp,.5f,.5f,camX,camY,W,H);DrawFutileSprite(cl,"JetFishEyeA",elbow,1,1,0,black,.5f,.5f,camX,camY,W,H);
        bool sat=s.WhiteHead||s.ForceSatellite;if(sat)DrawFutileSprite(cl,"MiniSatellite",head,1,1,RwVecToDeg(headDir)-90,black,.5f,.5f,camX,camY,W,H);else DrawFutileSprite(cl,"pixel",head,4,6,RwVecToDeg(headDir),black,.5f,.5f,camX,camY,W,H);if(sat&&s.SataFlasherLight>=99){s.SataVisible=!s.SataVisible;s.SataFlasherLight=0;}if(sat&&s.SataVisible){Vector2 q=head+headDir*5;Vector4 fc=Lerp(Vector4.One,s.LampOffColor,Next01(ref rng)*.1f);RenderExplicitLight(cl,q,6.4f,fc,.9f+Next01(ref rng)*.09f,camX,camY,W,H,true);}Vector2 prev=arm;for(int i=0;i<s.Coord.GetLength(0);i++){Vector2 q=Vector2.Lerp(s.Coord[i,1],s.Coord[i,0],ts);DrawFutileSprite(cl,"pixel",q,i%2==0?2:3,5,RwVecToDeg(q-prev),black,.5f,.5f,camX,camY,W,H);prev=q;}
    }

    private void DrawTutorialSparks(CommandList cl,TutorialTokenState s,float ts,float camX,float camY,int W,int H)
    {
        foreach(var p in s.Sparks){float vis=TInv(0,.5f,p.Life);if(Next01(ref s.Rng)>vis)continue;Vector2 q=Vector2.Lerp(p.LastPos,p.Pos,ts),last=Vector2.Lerp(p.LastLastPos,p.LastPos,ts);Vector4 c=p.Color;c.W=p.UnderWater ? .5f : 1f;DrawFutileSprite(cl,"pixel",q,1,Vector2.Distance(q,last)*vis,RwVecToDeg(last-q),c,.5f,0,camX,camY,W,H);}
    }

    private void DrawTutorialToken(CommandList cl,TutorialTokenState s,float ts,float camX,float camY,int W,int H,float rain)
    {
        Vector2 pos=Vector2.Lerp(s.LastPos,s.Pos,ts);float glitch=Lerp(s.LastGlitch,s.Glitch,ts),expand=Lerp(s.LastExpand,s.Expand,ts),power=Lerp(s.LastPower,s.Power,ts);Vector4 b=TutorialGoldCol(s,glitch);float goldAlpha=(s.Blue || s.Green || s.Red ? .75f : 1f)*Lerp(Lerp(.8f,.5f,MathF.Pow(glitch,.6f+.2f*Next01(ref s.Rng))),.7f,expand)*power;float goldDiameter=Lerp(s.Blue?110:100,300,expand);
        if(s.Blue||s.Green||s.White||s.Red||s.Dev){Vector4 gc=Lerp(Vector4.Zero,TutorialGold,.2f);RenderExplicitLight(cl,pos,goldDiameter*.5f,gc,goldAlpha,camX,camY,W,H,true);}else{DrawTutorialPass3Sprite(cl,"Futile_White",pos,goldDiameter,goldDiameter,0,new Vector4(1,1,1,goldAlpha),.5f,.5f,camX,camY,W,H,rain,8,true);}
        float mainAlpha=(1-glitch)*TInv(.5f,0,expand)*power*(s.UnderWater ? .5f : 1f);if(!s.Contract&&power>0)DrawTutorialPass3Sprite(cl,"JetFishEyeA",pos,1,1,0,new Vector4(b.X,b.Y,b.Z,mainAlpha),.5f,.5f,camX,camY,W,H,rain,22);
        Vector2 trail=Vector2.Lerp(s.Trail[^1],s.Trail[^2],ts);float trailAlpha=.75f*(1-glitch)*TInv(.5f,0,expand)*power*(s.UnderWater ? .5f : 1f),tsx=Next01(ref s.Rng)<glitch?1+20*Next01(ref s.Rng)*s.Glitch:1,tsy=Next01(ref s.Rng)<glitch?1+2*Next01(ref s.Rng)*Next01(ref s.Rng)*s.Glitch:1;if(!s.Contract&&power>0)DrawTutorialPass3Sprite(cl,"JetFishEyeA",trail,tsx,tsy,0,new Vector4(b.X,b.Y,b.Z,trailAlpha),.5f,.5f,camX,camY,W,H,rain,22);
        float lightAlpha,lightDiameter;if(s.UnderWater){lightAlpha=MathF.Sqrt(.9f*(1-glitch)*TInv(.5f,0,expand)*power);lightDiameter=Lerp(60,120,glitch);}else{lightAlpha=.9f*(1-glitch)*TInv(.5f,0,expand)*power;lightDiameter=Lerp(20,40,glitch);}Vector4 lc=(s.Blue||s.Green||s.White||s.Red||s.Dev)?Lerp(TutorialTokenColor(s),b,.4f):b;if(!s.Contract&&power>0){if(s.UnderWater)DrawTutorialPass3Sprite(cl,"Futile_White",pos,lightDiameter,lightDiameter,0,new Vector4(lc.X,lc.Y,lc.Z,lightAlpha),.5f,.5f,camX,camY,W,H,rain,23,true);else RenderExplicitLight(cl,pos,lightDiameter*.5f,lc,lightAlpha,camX,camY,W,H,true);}
        for(int line=0;line<4;line++){Vector2 a=Vector2.Lerp(s.Lines[line,1],s.Lines[line,0],ts);int ni=line==3?0:line+1;Vector2 z=Vector2.Lerp(s.Lines[ni,1],s.Lines[ni,0],ts);float ng=MathF.Pow(1-(1-Math.Max(s.Lines[line,3].X,s.Lines[ni,3].X))*(1-glitch),2)*(1-expand);if(Next01(ref s.Rng)<ng){z=Vector2.Lerp(a,z,Next01(ref s.Rng));a=s.Stalk==null?a:Vector2.Lerp(s.Stalk.LastHead,s.Stalk.Head,ts)+TSlerpDir(s.Stalk.LastHeadDir,s.Stalk.HeadDir,ts)*3;}float alpha=(1-ng)*power*(s.UnderWater ? .2f : 1f);float len=Vector2.Distance(a,z);if(power>0&&len>.01f)DrawTutorialPass3Sprite(cl,"pixel",a,1,len,RwVecToDeg(z-a),new Vector4(b.X,b.Y,b.Z,alpha),.5f,0,camX,camY,W,H,rain,22);}
        DrawTutorialSparks(cl,s,ts,camX,camY,W,H);
    }

    private bool RenderTutorialObject(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        double now=atmosphere?.RuntimeTime??0;float rain=(float)(atmosphere?.ShaderRainTime??now);Vector4 black=PalettePixel(paletteBytes,2,7);black.W=1;bool drew=false;
        if(o.Type.Equals("DeadTokenStalk",StringComparison.OrdinalIgnoreCase))
        {
            var s=GetTutorialDeadStalk(o,now);double ticks=Math.Max(0,now-s.LastTime)*40+s.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int i=0;i<steps;i++)StepTutorialStalk(doc,s.Stalk,null,ref s.Rng);DrawTutorialStalk(cl,s.Stalk,null,black,Math.Clamp((float)s.Carry,0,1),camX,camY,W,H,ref s.Rng);RuntimeObjectLog.WriteOnce("RENDER","DeadTokenStalk",o.DataClass,o.Representation,"Rain World 1.11.8 CollectToken.TokenStalk source-port: articulated IK arm + Bezier cable constraints + terrain collision + lamp decay; null token as Room.Loaded");return true;
        }
        if(!IsTutorialTokenType(o.Type))return false;
        var t=GetTutorialToken(o,now);if(!t.UnderWaterInitialized){int defaultWaterLevel=doc?.HasWater==true?doc.WaterLevel:-10;t.UnderWater=(int)MathF.Floor(o.Pos.Y/20f)<defaultWaterLevel;t.UnderWaterInitialized=true;}double tt=Math.Max(0,now-t.LastTime)*40+t.Carry;int st=Math.Clamp((int)Math.Floor(tt),0,8);t.Carry=tt-Math.Floor(tt);t.LastTime=now;Vector2 viewer=new(camX+W*.5f,camY+H*.5f);for(int i=0;i<st;i++)StepTutorialToken(doc,t,viewer);float ts=Math.Clamp((float)t.Carry,0,1);DrawTutorialStalk(cl,t.Stalk,t,black,ts,camX,camY,W,H,ref t.Rng);DrawTutorialToken(cl,t,ts,camX,camY,W,H,rain);drew=true;RuntimeObjectLog.WriteOnce("RENDER",o.Type,o.DataClass,o.Representation,"Rain World 1.11.8 CollectToken + TokenStalk: 40Hz hover/glitch/line/trail/spark state, articulated stalk, exact token flags/colors, Hologram shader port and GoldenGlow/FlatLight paths; standalone preview substitutes camera center for missing conscious Player distance only");return drew;
    }
}
