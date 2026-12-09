using System;
using System.Collections.Generic;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class GPVineState
    {
        public Vector2[] Pos=Array.Empty<Vector2>(), Last=Array.Empty<Vector2>(), Vel=Array.Empty<Vector2>();
        public float ConRad; public double LastTime=-1,Carry; public uint Rng=1;
        public readonly List<(float x,float y,float size,int sprite,float rotation)> Leaves=new();
    }
    private sealed class GPHarmSteamState
    {
        public readonly List<SteamParticleState> Particles=new();
        public float Duration,Frequency; public double LastTime=-1,Carry; public uint Rng=1;
    }
    private sealed class GPMudState
    {
        public float[] Height=Array.Empty<float>(),LastHeight=Array.Empty<float>(),Dist=Array.Empty<float>(),LastDist=Array.Empty<float>();
        public readonly List<(Vector2 pos,float radius,int age,int pop,int rise,int die,float dark)> Bubbles=new();
        public readonly List<(Vector2 pos,Vector2 vel,int age,int die,float dark)> Sparks=new();
        public double LastTime=-1,Carry; public uint Rng=1;
    }
    private sealed class GPArteryState { public int BubbleTimer; public float PushIntensity; public double LastTime=-1,Carry; public uint Rng=1; public readonly List<(Vector2 p,Vector2 v,float life)> Bubbles=new(); }

    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPVineState> gameplayVines=new();
    private static readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPHarmSteamState> gameplayHarmSteam=new();
    private static readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPMudState> gameplayMud=new();
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,GPArteryState> gameplayArtery=new();

    private static bool GPIsSolid(LevelDocument doc,Vector2 p)
    {
        int x=(int)MathF.Floor(p.X/20f),y=(int)MathF.Floor(p.Y/20f);
        return RainWorldRoomSpace.RuntimeTerrainAt(doc,x,y)==1;
    }
    private static void GPResolvePointTerrain(LevelDocument doc,ref Vector2 p,ref Vector2 v,float rad=2f)
    {
        int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);
        if(RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty)!=1)return;
        float l=tx*20f,r=l+20f,b=ty*20f,t=b+20f;
        float dl=MathF.Abs((p.X-r)-rad),dr=MathF.Abs((l-p.X)-rad),db=MathF.Abs((p.Y-t)-rad),dt=MathF.Abs((b-p.Y)-rad);
        float m=MathF.Min(MathF.Min(dl,dr),MathF.Min(db,dt));
        if(m==dl){p.X=r+rad+.01f;v.X=MathF.Max(0,v.X)*.2f;}
        else if(m==dr){p.X=l-rad-.01f;v.X=MathF.Min(0,v.X)*.2f;}
        else if(m==db){p.Y=t+rad+.01f;v.Y=MathF.Max(0,v.Y)*.2f;}
        else {p.Y=b-rad-.01f;v.Y=MathF.Min(0,v.Y)*.2f;}
    }

    private GPVineState GPGetVine(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atm)
    {
        Vector2 h=o.Handle.LengthSquared()>.0001f?o.Handle:new Vector2(FieldFloat(o,"handlePos.x",0),FieldFloat(o,"handlePos.y",100));
        float len=h.Length();
        // ClimbableVine -> Vine ctor receives (len*1.1+50)/3, then Vine allocates length/conRad
        // with conRad=10, so the physical segment count is (len*1.1+50)/30. Constructor then
        // multiplies conRad by 3 => the live connection radius is exactly 30px.
        int segs=Math.Max(2,(int)Math.Clamp((len*1.1f+50f)/30f,1f,200f));float con=30f;
        if(gameplayVines.TryGetValue(o,out var st)&&st.Pos.Length==segs)return st;
        st=new GPVineState{Pos=new Vector2[segs],Last=new Vector2[segs],Vel=new Vector2[segs],ConRad=con,Rng=(uint)Math.Max(1,HashCode.Combine(o.Pos.X,o.Pos.Y))};
        for(int i=0;i<segs;i++)
        {
            float a=GP01(ref st.Rng)*MathF.PI*2f,rr=GP01(ref st.Rng);Vector2 jitter=new(MathF.Cos(a)*rr,MathF.Sin(a)*rr);
            st.Pos[i]=st.Last[i]=Vector2.Lerp(o.Pos,o.Pos+h,i/(float)(segs-1))+jitter;
            a=GP01(ref st.Rng)*MathF.PI*2f;rr=GP01(ref st.Rng);st.Vel[i]=new Vector2(MathF.Cos(a)*rr,MathF.Sin(a)*rr);
        }
        int parts=Math.Clamp((int)((len*1.1f+50f)/10f),1,200);int leaves=Math.Max(0,parts/2+GPRangeInt(ref st.Rng,-1,6));
        for(int i=0;i<leaves;i++)st.Leaves.Add((Lerp(-1,1,GP01(ref st.Rng))*2,GP01(ref st.Rng),MathF.Pow(GP01(ref st.Rng),1.4f),GPRangeInt(ref st.Rng,0,5),GP01(ref st.Rng)*360f));
        gameplayVines[o]=st;return st;
    }
    private void GPStepVine(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,GPVineState st,float gravity)
    {
        Vector2 h=o.Handle;int n=st.Pos.Length;if(n<2)return;float len=h.Length();st.ConRad=30f;
        // Vine.Update pushApart after ClimbableVine divides .15 by 3 => .05.
        for(int i=2;i<n;i++)
        {
            Vector2 d=st.Pos[i]-st.Pos[i-2];float dl=d.Length();if(dl>.0001f){d/=dl;st.Vel[i-2]-=d*.05f;st.Vel[i]+=d*.05f;}
        }
        for(int i=1;i<n-1;i++)
        {
            st.Last[i]=st.Pos[i];float ga=MathF.Min(GPInverseLerp(2,5,i),GPInverseLerp(n-3,n-6,i));st.Vel[i].Y-=.9f*gravity*ga;
            // ClimbableVine adds low-gravity random sway weighted by sin(segment position*pi).
            if(gravity<1f){float a=GP01(ref st.Rng)*MathF.PI*2f,mag=.15f*GP01(ref st.Rng)*MathF.Sin(i/(float)(n-1)*MathF.PI)*(1f-gravity);st.Vel[i]+=new Vector2(MathF.Cos(a),MathF.Sin(a))*mag;}
            st.Pos[i]+=st.Vel[i];st.Vel[i]*=.999f;
            if(i>2)GPResolvePointTerrain(doc,ref st.Pos[i],ref st.Vel[i],2f);
        }
        void Anchor(){st.Pos[0]=o.Pos;st.Pos[n-1]=o.Pos+h;st.Vel[0]=st.Vel[n-1]=Vector2.Zero;}
        void Connect(int A,int B)
        {
            Vector2 d=st.Pos[A]-st.Pos[B];float dist=d.Length();if(dist<.0001f)return;Vector2 norm=d/dist;
            float inv=GPInverseLerp(0f,st.ConRad,dist);Vector2 corr=norm*((st.ConRad-dist)*.5f*inv);
            st.Pos[A]+=corr;st.Vel[A]+=corr;st.Pos[B]-=corr;st.Vel[B]-=corr;
        }
        // Vine.Update: ConnectToWalls, reverse pass, anchor, forward pass, anchor.
        Anchor();for(int A=n-1;A>0;A--)Connect(A,A-1);Anchor();for(int A=1;A<n;A++)Connect(A,A-1);Anchor();
        for(int i=1;i<n-1;i++)st.Vel[i]=st.Pos[i]-st.Last[i];
    }
    private Vector2 GPVinePoint(GPVineState s,float f)
    {
        if(s.Pos.Length==0)return Vector2.Zero;f=Math.Clamp(f,0,1)*(s.Pos.Length-1);int a=Math.Clamp((int)MathF.Floor(f),0,s.Pos.Length-1),b=Math.Clamp(a+1,0,s.Pos.Length-1);return Vector2.Lerp(s.Pos[a],s.Pos[b],f-a);
    }
    private bool RenderVineGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        var st=GPGetVine(doc,o,atm);double now=ObjectRuntimeTime(o,atm);if(st.LastTime<0)st.LastTime=now-1.0/40;double ticks=Math.Max(0,now-st.LastTime)*40+st.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);st.Carry=ticks-Math.Floor(ticks);st.LastTime=now;float grav=CBRoomGravity(IntegratedDevToolsRuntime.State,now);
        for(int k=0;k<steps;k++)GPStepVine(doc,o,st,grav);
        // MoreSlugcats.Vine ctor / VineGraphic.ApplyPalette. baseColor is sampled from the room palette,
        // then half of palette pixel (4,8) is added and PaletteDarkness()*0.1 is subtracted.
        // Our palette payload is 32x8, so row 8 is represented by the closest available row 7.
        Vector4 black=PalettePixel(pal,0,0);
        int px=15+Math.Abs((int)o.Pos.X)%9, py=2+Math.Abs((int)o.Pos.X)%2;
        Vector4 effect=PalettePixel(pal,px,py)+PalettePixel(pal,4,7)*.5f;
        float paletteDarkness=Math.Clamp(1f-PalettePixel(pal,30,7).X,0f,1f);
        effect-=new Vector4(paletteDarkness*.1f,paletteDarkness*.1f,paletteDarkness*.1f,0f);
        effect.X=Math.Clamp(effect.X,0f,1f);effect.Y=Math.Clamp(effect.Y,0f,1f);effect.Z=Math.Clamp(effect.Z,0f,1f);effect.W=1f;bool drew=false;
        for(int i=0;i<st.Pos.Length-1;i++){float f=i/(float)Math.Max(1,st.Pos.Length-1),fac=Math.Clamp(MathF.Sin(f*MathF.PI)*.4f,.3f,1f);DrawGameplayLine(cl,st.Pos[i],st.Pos[i+1],4f,Vector4.Lerp(black,effect,fac),cx,cy,W,H);drew=true;}
        foreach(var leaf in st.Leaves)
        {
            float eps=1f/Math.Max(2,st.Pos.Length-1);Vector2 p=GPVinePoint(st,leaf.y),pa=GPVinePoint(st,leaf.y-eps),pb=GPVinePoint(st,leaf.y+eps),tan=pb-pa;
            Vector2 perp=tan.LengthSquared()>.0001f?new Vector2(-tan.Y,tan.X)/tan.Length():Vector2.UnitX;p+=perp*leaf.x;
            float fac=Math.Clamp(MathF.Sin(leaf.y*MathF.PI)*.4f,.3f,1f);DrawFutileSprite(cl,"Leaf"+leaf.sprite,p,leaf.size,leaf.size,leaf.rotation,Vector4.Lerp(black,effect,fac),.5f,.9f,cx,cy,W,H);
        }
        RuntimeObjectLog.WriteOnce("RENDER","Vine",o.DataClass,o.Representation,"MoreSlugcats.ClimbableVine/ClimbableVineRenderer: two anchored ends, segment gravity/rope constraints, terrain collision, 4px long mesh + Leaf0..4 Midground preview");return drew;
    }

    private static GPHarmSteamState GPGetHarmSteam(IntegratedDevToolsState.ObjectInstance o)
    {if(gameplayHarmSteam.TryGetValue(o,out var s))return s;s=new GPHarmSteamState{Rng=(uint)Math.Max(1,HashCode.Combine(o.Pos.X,o.Pos.Y,911))};gameplayHarmSteam[o]=s;return s;}
    private void GPSpawnHarmSteam(GPHarmSteamState s,Vector2 pos,Vector2 vel,float intensity)
    {
        float life=Lerp(60,180,GP01(ref s.Rng)*intensity);float ang=GP01(ref s.Rng)*MathF.PI*2;
        var p=new SteamParticleState{Pos=pos,LastPos=pos,Origin=pos,Vel=vel,LifeTime=life,Life=1,LastLife=1,Rad=Lerp(108,286,GP01(ref s.Rng))*Lerp(.5f,1,intensity),Intensity=intensity,MoveDir=GP01(ref s.Rng)*360,UpForce=GP01(ref s.Rng)*100/life};p.Linger=pos+new Vector2(MathF.Cos(ang),MathF.Sin(ang))*GP01(ref s.Rng);p.LastLinger=p.Linger;s.Particles.Add(p);if(s.Particles.Count>128)s.Particles.RemoveAt(0);
    }
    private void GPStepHarmSteam(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,GPHarmSteamState s,double clock)
    {
        float duration=FieldFloat(o,"duration",.2f),freq=FieldFloat(o,"frequency",.5f),life=FieldFloat(o,"lifetime",.3f);Vector2 vel=o.Handle*.25f;
        s.Frequency+=1f/400f;if(s.Frequency>=freq){s.Duration+=1f/400f;GPSpawnHarmSteam(s,o.Pos,vel,life);if(s.Duration>=duration){s.Duration=0;s.Frequency=0;}}
        for(int i=s.Particles.Count-1;i>=0;i--){var p=s.Particles[i];p.LastLife=p.Life;p.LastPos=p.Pos;p.LastLinger=p.Linger;p.LastStretched=p.Stretched;p.Pos+=p.Vel;p.Life=Math.Max(0,p.Life-1f/p.LifeTime);if(p.Life<=0&&p.LastLife<=0){s.Particles.RemoveAt(i);continue;}if(i>0){var n=s.Particles[i-1];Vector2 b=Vector2.Lerp(p.Vel,n.Vel,.5f);p.Vel=Vector2.Lerp(p.Vel,b,.4f);n.Vel=Vector2.Lerp(n.Vel,b,.7f);p.Linger=n.Pos;}p.Stretched=InverseLerp(60,200,Vector2.Distance(p.Pos,p.Linger));p.MoveDir+=Lerp(-1,1,GP01(ref s.Rng))*50;p.Vel*=.8f;float a=p.MoveDir*MathF.PI/180;p.Vel+=new Vector2(MathF.Sin(a),MathF.Cos(a))*(1.8f*p.Intensity*p.Life);p.Vel.Y+=2.8f*p.Intensity*p.UpForce;if(GPWindPoint(IntegratedDevToolsRuntime.State,p.Pos,clock,out float wt)){if(MathF.Sign(p.Vel.X)!=MathF.Sign(wt)||MathF.Abs(p.Vel.X)<=MathF.Abs(wt))p.Vel.X=Lerp(p.Vel.X,wt,.02f);}p.Pos.X=Math.Clamp(p.Pos.X,0,RainWorldRoomSpace.RuntimeWidth(doc)*20f);p.Pos.Y=Math.Clamp(p.Pos.Y,0,RainWorldRoomSpace.RuntimeHeight(doc)*20f);}
    }
    private static bool GPWindPoint(IntegratedDevToolsState state,Vector2 point,double clock,out float target)
    {
        target=0f;if(state?.Objects==null)return false;
        foreach(var w in RainWorldGameplayPlacedObjects.OfType(state,"WindRect"))
        {
            string[] t=(w.RawData??"").Split('~');
            float F(int i,float d=0f)=>i<t.Length&&float.TryParse(t[i],System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out float q)?q:d;
            string group=t.Length>7?t[7]:"Visuals";
            // WindAffectsObject: smoke particles are affected by Visuals and by Creatures (which means all supported groups).
            if(!group.Equals("Visuals",StringComparison.OrdinalIgnoreCase)&&!group.Equals("Creatures",StringComparison.OrdinalIgnoreCase))continue;
            Vector2 a=Vector2.Zero,b=new(F(0,0),F(1,40)),c=new(F(2,40),F(3,40)),d=new(F(4,40),F(5,0)),q=point-w.Pos;
            static float Cross(Vector2 x,Vector2 y,Vector2 z)=>(y.X-x.X)*(z.Y-x.Y)-(y.Y-x.Y)*(z.X-x.X);
            float c1=Cross(a,b,q),c2=Cross(b,c,q),c3=Cross(c,d,q),c4=Cross(d,a,q);
            if(!((c1>=0&&c2>=0&&c3>=0&&c4>=0)||(c1<=0&&c2<=0&&c3<=0&&c4<=0)))continue;
            target=F(6,0)*(80f+10f*MathF.Sin((float)clock/40f*2f));return true;
        }
        return false;
    }

    private bool RenderHarmfulSteamGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        var s=GPGetHarmSteam(o);double now=ObjectRuntimeTime(o,atm);if(s.LastTime<0)s.LastTime=now-1.0/40;double ticks=Math.Max(0,now-s.LastTime)*40+s.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int k=0;k<steps;k++)GPStepHarmSteam(doc,o,s,now*40.0);
        Vector4 fog=PalettePixel(pal,1,7);float fm=Lerp(.03f,.35f,PalettePixel(pal,30,7).X);Vector4 col=Vector4.Lerp(fog,Vector4.One,fm);float rain=(float)now*.015f;foreach(var p in s.Particles){float mid=MathF.Max(0,MathF.Sin(p.Life*MathF.PI)),tt=MathF.Pow(MathF.Max(0,Lerp(mid,1-p.Life,.7f)),.8f);float r0=Lerp(4,p.Rad,tt+p.Stretched),r1=1.5f*Lerp(2,p.Rad,tt),r2=Lerp(4,p.Rad,tt);DrawSteamQuad(cl,p.Pos,p.Linger,r0,Vector2.Distance(p.Pos,p.Linger)+r2,new Vector4(col.X,col.Y,col.Z,p.Life),cx,cy,W,H,rain,true);DrawSteamQuad(cl,p.Pos,p.Pos,r1,r1,new Vector4(col.X,col.Y,col.Z,p.Life),cx,cy,W,H,rain,false);}RuntimeObjectLog.WriteOnce("RENDER","HarmfulSteam",o.DataClass,o.Representation,"HarmfulSteam.Update + Smoke.SteamSmoke: duration/frequency 1/400 cadence, handlePos*0.25 velocity, lifetime as SteamSmoke intensity, Water-container Steam shader visuals");return s.Particles.Count>0;
    }

    internal static bool GameplayHarmfulSteamHits(Vector2 contactProjected)
    {
        foreach(var kv in gameplayHarmSteam)
            foreach(var p in kv.Value.Particles)
                if(p.Life>.9f&&Vector2.Distance(p.Pos,contactProjected)<10f)return true;
        return false;
    }

    internal static void GameplayMudContact(IntegratedDevToolsState.ObjectInstance o,RainWorldBodyChunk chunk)
    {
        if(o==null||chunk==null)return;var s=GPGetMud(o);if(s.Height.Length<2)return;
        float x0=MathF.Min(o.Pos.X,o.Pos.X+o.Handle.X),x1=MathF.Max(o.Pos.X,o.Pos.X+o.Handle.X),top=MathF.Max(o.Pos.Y,o.Pos.Y+o.Handle.Y),num1=chunk.Pos.Y-top;
        if(num1>chunk.Rad||x1-x0<.001f)return;float chord=num1<0?chunk.Rad:MathF.Sqrt(MathF.Max(0,chunk.Rad*chunk.Rad-num1*num1));
        int Prev(float x)=>(int)(((x-x0)/(x1-x0))*s.Height.Length);
        int a=Math.Clamp(Prev(chunk.Pos.X-chord),0,s.Height.Length-1),b=Math.Clamp(Prev(chunk.Pos.X+chord)+1,0,s.Height.Length-1);if(a==b)return;
        if(chunk.Pos.Y-chunk.LastPos.Y<-9f && chunk.LastPos.Y-chunk.Rad>top && chunk.Pos.Y-chunk.Rad<=top)
        {
            int n=GPRangeInt(ref s.Rng,3,10);for(int k=0;k<n;k++){float ang=Lerp(-45f,45f,GP01(ref s.Rng))*MathF.PI/180f,mag=Lerp(5f,12f,MathF.Pow(GP01(ref s.Rng),2f));Vector2 v=new(-MathF.Sin(ang)*mag,MathF.Cos(ang)*mag);Vector2 p=new(chunk.Pos.X+Lerp(-chunk.Rad,chunk.Rad,GP01(ref s.Rng)),top);s.Sparks.Add((p,v,0,GPRangeInt(ref s.Rng,80,91),Lerp(.5f,.9f,GP01(ref s.Rng))));}
        }
        for(int i=a;i<=b;i++){float f=(i-a)/(float)(b-a);s.Height[i]=Math.Clamp(s.Height[i]+(f-.5f)*chunk.Vel.X*.5f,-10f,10f);s.Dist[i]=Lerp(s.Dist[i],1f,.1f);}
    }

    private static GPMudState GPGetMud(IntegratedDevToolsState.ObjectInstance o)
    {
        int count=Math.Max(3,Math.Max(2,(int)MathF.Round(MathF.Abs(o.Handle.X)/10f))+1);
        if(!gameplayMud.TryGetValue(o,out var s)){s=new GPMudState{Rng=(uint)Math.Max(1,HashCode.Combine(o.Pos.X,o.Pos.Y,123))};gameplayMud[o]=s;}
        if(s.Height.Length!=count){Array.Resize(ref s.Height,count);Array.Resize(ref s.LastHeight,count);Array.Resize(ref s.Dist,count);Array.Resize(ref s.LastDist,count);}
        return s;
    }
    private void GPStepMud(LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,GPMudState s)
    {
        Array.Copy(s.Height,s.LastHeight,s.Height.Length);Array.Copy(s.Dist,s.LastDist,s.Dist.Length);
        for(int i=0;i<s.Height.Length;i++){float n=s.LastHeight[i]*.9f;if(i>0)n+=s.LastHeight[i-1]*.05f;if(i<s.Height.Length-1)n+=s.LastHeight[i+1]*.05f;s.Height[i]=n*.997f;s.Dist[i]=Math.Max(0,s.Dist[i]-.003f);}
        float x0=MathF.Min(o.Pos.X,o.Pos.X+o.Handle.X),x1=MathF.Max(o.Pos.X,o.Pos.X+o.Handle.X),top=MathF.Max(o.Pos.Y,o.Pos.Y+o.Handle.Y),width=MathF.Abs(x1-x0);
        // MudPit.SpawnBubbles: one random trial/tick, probability Rect.width/5000.
        if(width>0&&GP01(ref s.Rng)<width/5000f){Vector2 p=new(Lerp(x0,x1,GP01(ref s.Rng)),top);if(!GPIsSolid(doc,p)){float rad=Lerp(2.5f,5.5f,GP01(ref s.Rng));int die=GPRangeInt(ref s.Rng,60,180);int pop=Math.Max(die-10,(die+1)/2),rise=GPRangeInt(ref s.Rng,Math.Max(1,die/2),Math.Max(2,die));s.Bubbles.Add((p,rad,0,pop,rise,die,Lerp(.5f,.9f,GP01(ref s.Rng))));}}
        for(int i=s.Bubbles.Count-1;i>=0;i--)
        {
            var b=s.Bubbles[i];b.age++;
            if(b.age==b.pop)
            {
                int n=GPRangeInt(ref s.Rng,0,4);for(int k=0;k<n;k++){float ang=Lerp(-45f,45f,GP01(ref s.Rng))*MathF.PI/180f,mag=Lerp(5f,12f,MathF.Pow(GP01(ref s.Rng),2f));Vector2 v=new(-MathF.Sin(ang)*mag,MathF.Cos(ang)*mag);s.Sparks.Add((b.pos,v,0,GPRangeInt(ref s.Rng,80,91),b.dark));}
            }
            if(b.age>=b.die)s.Bubbles.RemoveAt(i);else s.Bubbles[i]=b;
        }
        for(int i=s.Sparks.Count-1;i>=0;i--){var q=s.Sparks[i];q.age++;q.pos+=q.vel;q.vel*=.96f;q.vel.Y-=.35f;if(q.age>=q.die)s.Sparks.RemoveAt(i);else s.Sparks[i]=q;}
    }
    private bool RenderMudPitGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        var s=GPGetMud(o);double now=ObjectRuntimeTime(o,atm);if(s.LastTime<0)s.LastTime=now-1.0/40;double ticks=Math.Max(0,now-s.LastTime)*40+s.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;for(int k=0;k<steps;k++)GPStepMud(doc,o,s);
        float x0=MathF.Min(o.Pos.X,o.Pos.X+o.Handle.X),x1=MathF.Max(o.Pos.X,o.Pos.X+o.Handle.X),y0=MathF.Min(o.Pos.Y,o.Pos.Y+o.Handle.Y),y1=MathF.Max(o.Pos.Y,o.Pos.Y+o.Handle.Y);
        if(x1-x0<.001f||y1-y0<.001f)return false;
        // MudPit.ApplyPalette is regionParams.mudColor, not a hard-coded brown when region properties exist.
        Vector4 mud=CBRegionParams(doc).MudColor;mud.W=1f;Vector4 black=PalettePixel(pal,0,0);black.W=1f;float rain=ObjectShaderTime(o,atm);
        // RoomCamera.Update exact global-light branch (ghostMode==0 in standalone preview):
        // Clouds==0 => _light=1. Otherwise _light=Lerp(a,-1,Clouds), with a=1 for non-danger rooms.
        // We do not invent palette brightness here; _light is a room/cycle global, not a palette sample.
        float cloudsAmount=Math.Clamp(atm?.CurrentSettings?.Clouds??0f,0f,1f);
        float rainCycleLight=1f; // preview has no complete RainCycle.ShaderLight clock yet; neutral-cycle value is 1.
        float light=cloudsAmount<=0f?1f:Lerp(rainCycleLight,-1f,cloudsAmount);

        // Source-exact TriangleMesh topology: three vertices per surface sample with UV.y = -1,0,1.
        // The third row is RoomCamera.ApplyDepth(...,30), which gives the mud its characteristic projected depth wall.
        int n=s.Height.Length;var sv=new List<Pass3Vertex>(n*3);var si=new List<ushort>(Math.Max(0,(n-1)*12));
        // RoomCamera.DrawSprites passes timeStacker; use the current 40Hz fractional carry so surface
        // and disturbance interpolate between last/current arrays instead of visibly stepping.
        float timeStacker=Math.Clamp((float)s.Carry,0f,1f);
        for(int i=0;i<n;i++)
        {
            float f=i/(float)Math.Max(1,n-1),x=Lerp(x0,x1,f),h=Lerp(s.LastHeight[i],s.Height[i],timeStacker),d=Math.Clamp(Lerp(s.LastDist[i],s.Dist[i],timeStacker),0f,1f),edge=Math.Min(Math.Min(f,1f-f)*(x1-x0)/60f,1f);
            Vector2 p0=new(x,y0),p1=new(x,y1+h*.4f),p2=ApplyDepthExact(new Vector2(x,y1+h),30f,cx,cy);
            Vector4 vc=new(mud.X,mud.Y,mud.Z,d);
            // Pass3 ScreenUV already follows the room/LevelTex convention used everywhere else in the runtime:
            // Y grows upward from the camera origin.  Do NOT pre-flip MudPit/MudDecal here.  The 0.3.224
            // pass flipped this value before the shader, which mirrored all screen-space decal noise/alpha on Y.
            sv.Add(new Pass3Vertex(ToClip(p0,cx,cy,W,H),new Vector2(edge,-1),new Vector2((p0.X-cx)/W,(p0.Y-cy)/H),vc,p0));
            sv.Add(new Pass3Vertex(ToClip(p1,cx,cy,W,H),new Vector2(edge,0), new Vector2((p1.X-cx)/W,(p1.Y-cy)/H),vc,p1));
            sv.Add(new Pass3Vertex(ToClip(p2,cx,cy,W,H),new Vector2(edge,1), new Vector2((p2.X-cx)/W,(p2.Y-cy)/H),vc,p2));
            if(i<n-1){ushort a=(ushort)(i*3);si.Add(a);si.Add((ushort)(a+1));si.Add((ushort)(a+4));si.Add(a);si.Add((ushort)(a+4));si.Add((ushort)(a+3));si.Add((ushort)(a+1));si.Add((ushort)(a+2));si.Add((ushort)(a+5));si.Add((ushort)(a+1));si.Add((ushort)(a+5));si.Add((ushort)(a+4));}
        }
        var rs=atm?.CurrentSettings;
        // RoomCamera sets _cloudsSpeed=1+3*ghostMode. With ghostMode==0 the vanilla value is 1.
        // Keep the editor's cloud-motion toggle/speed as an explicit preview override around that vanilla baseline.
        float cloudsSpeed=(atm?.CloudMovement==false||atm?.ShowEffects==false)?0f:Math.Max(.0001f,atm?.CloudShaderSpeed??1f);
        float fog=ComputeFogAmountFromPaletteBytes(pal);
        float lang=(doc.LightAngle+90f)*MathF.PI/180f;Vector4 sourceLight=new(MathF.Cos(lang),MathF.Sin(lang),1f/1400f,1f/800f);
        float waterLevel=-10f;if(doc.HasWater){float surf=atm?.Water?.OriginalWaterLevel??(doc.WaterLevel*20f+10f);waterLevel=GPInverseLerp(800f,0f,surf+100f-cy);}
        Vector4 env=new(rs!=null&&rs.WetTerrain?1f:0f,waterLevel,PalettePixel(pal,30,7).X,0f);
        bool drew=false;

        // MudDecal is literally TriangleMesh.MakeGridMesh(...,3): a 4x4 vertex grid. UVs at inner rows/cols are 0.5.
        // Geometry is Rect.CloneWithExpansion(abs(decalSize)), with top expansion halved.
        // IMPORTANT: MudPit.AddToContainer puts sprite[1] (MudDecal) at Sand index 0, BEHIND the surface mesh.
        // The previous standalone pass drew the surface first and decal second, which composited the decal on top and
        // was one of the biggest reasons the pit looked like a glowing overlay instead of embedded mud.
        float decal=MathF.Abs(FieldFloat(o,"decalSize",15f));
        if(decal>0.001f)
        {
            float ex0=x0-decal,ex3=x1+decal,ey0=y0-decal,ey3=y1+decal*.5f;
            float[] xs={ex0,x0,x1,ex3},ys={ey0,y0,y1,ey3};float[] us={0,.5f,.5f,1},vs={0,.5f,.5f,1};
            var dv=new List<Pass3Vertex>(16);var di=new List<ushort>(54);for(int yy=0;yy<4;yy++)for(int xx=0;xx<4;xx++){Vector2 p=new(xs[xx],ys[yy]);dv.Add(new Pass3Vertex(ToClip(p,cx,cy,W,H),new Vector2(us[xx],vs[yy]),new Vector2((p.X-cx)/W,(p.Y-cy)/H),mud,p));}
            for(int yy=0;yy<3;yy++)for(int xx=0;xx<3;xx++)
            {
                // The middle grid cell is exactly MudPit.Rect. In vanilla it is fully behind the
                // MudPit surface in the Sand container; omitting it here reproduces that occlusion
                // with the live _SlopedTerrainMask participating through the shared terrain-mask pipeline.
                if(xx==1&&yy==1)continue;
                ushort a=(ushort)(yy*4+xx),b=(ushort)(a+1),c=(ushort)(a+4),d=(ushort)(c+1);
                di.Add(a);di.Add(b);di.Add(d);di.Add(a);di.Add(d);di.Add(c);
            }
            drew|=DrawPass3Mesh(cl,dv,di,39,extraWhiteView,rain,new Vector4(light,cloudsSpeed,fog,0f),false,W,H,noise2Override:cloudTextureAsset?.View??activeCameraBindings?.Noise2View??activeCameraBindings?.NoiseView,grabOverride:activeCameraBindings?.GrabView,p2:sourceLight,p3:env);
        }
        // Surface mesh is above MudDecal in the Sand container, exactly as MudPit.AddToContainer establishes.
        drew|=DrawPass3Mesh(cl,sv,si,38,extraWhiteView,rain,new Vector4(light,cloudsSpeed,fog,0f),false,W,H,grabOverride:activeCameraBindings?.GrabView,p2:sourceLight,p3:env);
        foreach(var b in s.Bubbles){float age=b.age+timeStacker,rise=GPInverseLerp(0,b.rise,age),pop=GPInverseLerp(b.pop,b.die,age),scale=b.radius*rise/5.5f;Vector2 bp=ApplyDepthExact(b.pos-new Vector2(0,b.radius*(1-rise)),5f,cx,cy);Vector4 bc=Vector4.Lerp(mud,black,b.dark);DrawFutileSprite(cl,"QuarterPips2",bp,scale*(1-pop),scale,90,bc,.5f,.5f,cx,cy,W,H);}
        foreach(var q in s.Sparks){float life=1f-q.age/(float)Math.Max(1,q.die);Vector4 sc=Vector4.Lerp(mud,black,q.dark);sc.W=life;DrawGameplayLine(cl,q.pos-q.vel*.35f,q.pos,Math.Max(.5f,1.5f*life),sc,cx,cy,W,H);}
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","MudPit",o.DataClass,o.Representation,$"MudPit 1.11.8 decal parity: real cloudsTexture + hidden-centre occlusion + mudColor fringe; authoritative region mudColor=({mud.X:0.###},{mud.Y:0.###},{mud.Z:0.###}); Futile_White color path; exact 4x4 grid/Sand order, room light, bubbles + splashes");return drew;
    }

    private GPArteryState GPGetArtery(IntegratedDevToolsState.ObjectInstance o)
    {if(gameplayArtery.TryGetValue(o,out var s))return s;s=new GPArteryState{Rng=(uint)Math.Max(1,HashCode.Combine(o.Pos.X,o.Pos.Y,333))};gameplayArtery[o]=s;return s;}
    private bool RenderMSArteryPushGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        var s=GPGetArtery(o);double now=ObjectRuntimeTime(o,atm);if(s.LastTime<0)s.LastTime=now-1.0/40;double ticks=Math.Max(0,now-s.LastTime)*40+s.Carry;int steps=Math.Clamp((int)Math.Floor(ticks),0,8);s.Carry=ticks-Math.Floor(ticks);s.LastTime=now;float grav=CBRoomGravity(IntegratedDevToolsRuntime.State,now);for(int k=0;k<steps;k++){s.PushIntensity=Lerp(s.PushIntensity,GPInverseLerp(1,0,grav),.2f);if(s.PushIntensity>.2f){if(s.BubbleTimer<=0){float a=GP01(ref s.Rng)*MathF.PI*2,r=o.Handle.Length();Vector2 p=o.Pos+new Vector2(MathF.Cos(a),MathF.Sin(a))*r;Vector2 d=o.Handle.LengthSquared()>.001f?Vector2.Normalize(o.Handle):Vector2.UnitY;s.Bubbles.Add((p,d*9,1));s.BubbleTimer=GPRangeInt(ref s.Rng,10,15);}else s.BubbleTimer--;}for(int i=s.Bubbles.Count-1;i>=0;i--){var b=s.Bubbles[i];b.p+=b.v;b.life-=1f/60f;if(b.life<=0)s.Bubbles.RemoveAt(i);else s.Bubbles[i]=b;}}foreach(var b in s.Bubbles)DrawFutileSprite(cl,"Circle20",b.p,.15f,.15f,0,new Vector4(.8f,.9f,1,b.life),.5f,.5f,cx,cy,W,H);RuntimeObjectLog.WriteOnce("RENDER","MSArteryPush",o.DataClass,o.Representation,"MoreSlugcats.MSArteryWaterFlow: gravity->PushIntensity lerp, 10-15 tick bubbles in handle radius, Dir*9; body push is applied in creature pre-physics");return s.Bubbles.Count>0;
    }

    private bool RenderKarmaShrineGameplay(CommandList cl,LevelDocument doc,IntegratedDevToolsState.ObjectInstance o,float cx,float cy,int W,int H,RuntimeAtmosphereLayer atm,byte[] pal)
    {
        float rad=Math.Max(0,o.Handle.Length()),f=(float)(atm?.RuntimeTime??0)*.8f;Vector4 gold=new(1f,.73f,.368f,1),yellow=new(1,1,0,1),black=PalettePixel(pal,2,7);Vector4 c=Vector4.Lerp(Vector4.Lerp(gold,yellow,.25f+MathF.Sin(f)/5f),black,.6f-MathF.Sin(f)/5f);bool ok=DrawFutileSprite(cl,"smallKarma9-9",o.Pos,rad/20f,rad/20f,0,c,.5f,.5f,cx,cy,W,H);if(!ok){DrawGameplayRing(cl,o.Pos,rad,3,c,cx,cy,W,H);ok=true;}RuntimeObjectLog.WriteOnce("RENDER","KarmaShrine",o.DataClass,o.Representation,"MoreSlugcats.HRKarmaShrine: KarmaSymbolSprite(true,9/9), scale Radius/20, Midground pulsing SaturatedGold/yellow->palette black; session karma mutation remains game-owned");return ok;
    }
}
