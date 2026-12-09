using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 0.3.98 Final11 shader-source + gizmo-position correction pass.
// Every adapter below is traced from Rain World 1.11.8 Assembly-CSharp. When the game uses a
// loose ShaderLab/Unity shader whose source is not present in Assembly-CSharp, the CPU geometry,
// parameters, animation, sprite choice and container intent are preserved and the shader is
// represented semantically rather than silently pretending the missing ShaderLab is exact.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class FlameJetRuntime
    {
        public readonly Vector2[] Pos=new Vector2[12],LastPos=new Vector2[12],Perp=new Vector2[12],LastPerp=new Vector2[12];
        public readonly float[] Scale=new float[12],LastScale=new float[12],Intensity=new float[12],Temperature=new float[12];
        public Vector2 LightPos,LastLightPos;
        public double LastTime=-1,Carry;
        public float Time,Downwards;
        public uint Rng=1;
        public float IndividualOffset;
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,FlameJetRuntime> flameJetStates=new();

    private sealed class RodRuntime { public double LastTime=-1,Carry; public int Tick=360; public uint Rng=1; }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,RodRuntime> rodStates=new();

    private sealed class UrbanPuppetPartRuntime
    {
        public string Type="",Sprite="Futile_White";
        public UrbanPuppetPartRuntime Owner;
        public readonly List<UrbanPuppetPartRuntime> Children=new();
        public Vector2 Pivot,Attach,Scale,Pos;
        public float Depth,Variation,InitialRotation,Rotation,OwnerRotationInfluence,FinalRotation;
        public bool Reversed;
    }
    private sealed class UrbanWalker
    {
        public bool Vehicle,Reverse;
        public float Progress,Duration,Depth,Step,Phase,Variation;
        public UrbanPuppetPartRuntime Puppet;
    }
    private sealed class UrbanPathRuntime
    {
        public readonly List<UrbanWalker> Walkers=new();
        public double LastTime=-1,Carry;
        public int PersonCounter=160,VehicleCounter=80;
        public uint Rng=1;
        public int Signature;
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,UrbanPathRuntime> urbanPathStates=new();

    private sealed class KarmaFlowerRuntime
    {
        public Vector2 Pos,LastPos,Ideal,Root,Direction,Vel;
        public float Radius,Depth,GlowStrength,GlowRadius,Influence;
    }
    private sealed class KarmaLightRuntime { public Vector2 Pos; public float Alpha,Rad; }
    private sealed class KarmaPatchRuntime
    {
        public int Signature;
        public readonly List<KarmaFlowerRuntime> Flowers=new();
        public readonly List<KarmaLightRuntime> Lights=new();
        public double LastTime=-1,Carry;
        public float WindScroll;
        public uint Rng=1;
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,KarmaPatchRuntime> karmaStates=new();

    private static readonly string[] UrbanHelmet={"LizardHead0.2","LizardHead0.5","LizardHead0.7","LizardHead1.4","LizardHead2.1","LizardHead2.7","LizardHead3.2","LizardHead3.3","EelJaw2A","HeadA4","JetFish8","KrakenShield0","MirosLeg"};
    private static readonly string[] UrbanLower={"JetFish8","JetFish7","JetFish0","Cicada7body","HeadA11","HeadA9","KrakenHead7","LizardHead1.5","LizardHead1.6","LizardHead1.7"};
    private static readonly string[] UrbanUpper={"JetFish8","JetFish7","JetFish0","JetFish1","Cicada1body","Cicada2body","Cicada7body","HeadA11","HeadA9","KrakenHead7","KrakenHead1","KrakenHead2","KrakenHead3"};
    private static readonly string[] UrbanUpperArm={"deerLegA1","deerLegA2","deerLegB1","deerLegB2"};
    private static readonly string[] UrbanLowerArm={"JetFish4","LizardArm_09","LizardArm_27","LizardArm_36","LizardArm_45","LizardArm_45","LizardArm_54","PlayerArm12","PlayerArm11"};
    private static readonly string[] UrbanDecor={"ScavengerHandA","SnailHead","SpiderLeg0B","SpiderLeg1A","SpiderLeg1B","SpiderLeg2B","EelJaw2B","LizardBubble4","LizardScaleA4","LizardScaleA3","MirosLeg"};

    private void DecorationPass3AtlasNamesForType(string type,HashSet<string> wanted)
    {
        if(string.Equals(type,"KarmaFlowerPatch",StringComparison.OrdinalIgnoreCase))
        { wanted.Add("KarmaPetal");wanted.Add("FoodCircleA");return; }
        if(string.Equals(type,"UrbanLifePath",StringComparison.OrdinalIgnoreCase))
        {
            foreach(var a in UrbanHelmet)wanted.Add(a);foreach(var a in UrbanLower)wanted.Add(a);foreach(var a in UrbanUpper)wanted.Add(a);foreach(var a in UrbanUpperArm)wanted.Add(a);foreach(var a in UrbanLowerArm)wanted.Add(a);foreach(var a in UrbanDecor)wanted.Add(a);
        }
    }

    private static float EaseTriangle(float x,float a)
    {
        a=Math.Clamp(a,.0001f,.9999f);float v=x<a?x/a:(1f-x)/(1f-a);return v*(2f-v);
    }
    private static float SmoothSin(float v){v=Math.Clamp(v,0f,1f);return MathF.Sin((v-.5f)*MathF.PI)*.5f+.5f;}
    private static float FlameNoise(float t)=>(MathF.Sin(t*199934.125f)+MathF.Sin(t*179994.125f))*.25f+.5f;
    private static float FlamePerlin(float t)
    {
        float f1=t*2.3f,n1=f1-MathF.Floor(f1),b1=MathF.Floor(f1),p1=Lerp(FlameNoise(b1),FlameNoise(b1+1),SmoothSin(n1));
        float f2=t*5.3f,n2=f2-MathF.Floor(f2),b2=MathF.Floor(f2),p2=Lerp(FlameNoise(b2),FlameNoise(b2+1),SmoothSin(n2));
        return (p1+p2)*.5f;
    }
    private static float FlameAnim(string type,float t)
    {
        if(type.Equals("Sine",StringComparison.OrdinalIgnoreCase))return MathF.Sin(t)*.5f+.5f;
        if(type.Equals("Perlin",StringComparison.OrdinalIgnoreCase))return FlamePerlin(t);
        return t;
    }
    private static Vector2 Perp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 SafeNorm(Vector2 v)=>v.LengthSquared()<1e-8f?Vector2.UnitY:Vector2.Normalize(v);
    private static float QuadIn(float t)=>t*t;
    private static float QuadOut(float t)=>1f-(1f-t)*(1f-t);
    // RWCustom.Custom.ApplyDepthOnVector + RoomCamera.ApplyDepth from Rain World 1.11.8.
    private static Vector2 ApplyDepthExact(Vector2 v,float d,float camX,float camY)
    {
        Vector2 depthPoint=new(camX+700f,camY+533.3334f);
        d*=-.025f;v-=depthPoint;d=(10f-d)*.1f;v/=Math.Max(.0001f,d);v+=depthPoint;return v;
    }
    private static Vector2 ApplyUrbanCandleDepth(Vector2 v,float depth,float camX,float camY)=>ApplyDepthExact(v,(1f-depth)*30f-5f,camX,camY);

    private bool DrawDecorationQuadUv(CommandList cl,RawDecorationAsset a,Vector2 p0,Vector2 p1,Vector2 p2,Vector2 p3,Vector2 uv0,Vector2 uv1,Vector2 uv2,Vector2 uv3,Vector4 color,float camX,float camY,int W,int H)
    {
        if(a?.Set==null||a.View==null||spriteDrawCursor>=SpriteDrawSlots)return false;
        var v=new[]{new TexVertex(ToClip(p0,camX,camY,W,H),uv0,color),new TexVertex(ToClip(p1,camX,camY,W,H),uv1,color),new TexVertex(ToClip(p2,camX,camY,W,H),uv2,color),new TexVertex(ToClip(p3,camX,camY,W,H),uv3,color)};
        uint vs=(uint)(spriteDrawCursor++*4);cl.UpdateBuffer(texVb,vs*(uint)System.Runtime.InteropServices.Marshal.SizeOf<TexVertex>(),v);cl.SetPipeline(texPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,a.Set);cl.DrawIndexed(6,1,0,(int)vs,0);return true;
    }

    private static float FlameLeanTowardLarger(Vector2 oa,Vector2 ob)
    {
        float ma=oa.Length(),mb=ob.Length(),d=ma-mb,sign=MathF.Sign(d);
        float den=Math.Max(0,-sign*mb)+Math.Max(0,sign*ma);
        return MathF.Abs(den)<1e-8f?.5f:.5f-d/den*.5f;
    }
    private static Vector2 FlamePerp(Vector2[] p,int i)
    {
        int ia=Math.Clamp(i-1,0,p.Length-1),io=Math.Clamp(i,0,p.Length-1),ib=Math.Clamp(i+1,0,p.Length-1);
        Vector2 a=p[ia],o=p[io],b=p[ib];
        if(a==o&&o==b)return Vector2.Zero;
        if(a==o)a-=b-o;if(b==o)b-=a-o;
        Vector2 oa=o-a,ob=b-o;
        return Perp(SafeNorm(Vector2.Lerp(SafeNorm(oa),SafeNorm(ob),FlameLeanTowardLarger(a-o,b-o))));
    }
    private static float FlameIntersectionRadius(Vector2[] p,Vector2[] perp,int i)
    {
        int a=Math.Max(0,i-1),b=Math.Min(p.Length-1,i+1);if(a==i&&b==i)return 20f;
        try
        {
            Vector2 q1=LineIntersection(p[a],p[a]+perp[a]*20f,p[i],p[i]+perp[i]*20f)-p[a];
            Vector2 q2=LineIntersection(p[i],p[i]+perp[i]*20f,p[b],p[b]+perp[b]*20f)-p[a];
            float r=Math.Min(q1.Length(),q2.Length());return float.IsFinite(r)&&r>0?r:20f;
        }
        catch{return 20f;}
    }

    private void TickFlameJet(FlameJetRuntime st,IntegratedDevToolsState.ObjectInstance o,float cycleFade)
    {
        for(int i=0;i<12;i++){st.LastPos[i]=st.Pos[i];st.LastPerp[i]=st.Perp[i];}
        st.LastLightPos=st.LightPos;
        Vector2 target=new(FieldFloat(o,"target.x",0),FieldFloat(o,"target.y",100));target*=cycleFade;
        float intensity=Math.Clamp(FieldFloat(o,"intensity",1),0,1),temperature=Math.Clamp(FieldFloat(o,"temperature",0),0,1);
        string ia=FieldString(o,"intensityAnim","None"),ta=FieldString(o,"temperatureAnim","None");
        float iMin=Math.Clamp(FieldFloat(o,"intensityMin",0),0,1),iMax=Math.Clamp(FieldFloat(o,"intensityMax",1),iMin,1);
        float tMin=Math.Clamp(FieldFloat(o,"temperatureMin",0),0,1),tMax=Math.Clamp(FieldFloat(o,"temperatureMax",1),tMin,1);
        bool link=FieldBool(o,"linkTempToIntens",false);float width=FieldFloat(o,"width",.25f)*4f;
        // Vanilla UpdateJetPos consumes the downwards value from the previous tick; Update() refreshes it only after jet/intensity/temperature.
        float down=st.Downwards;
        Vector2 target15=target*1.5f;
        st.LightPos=new Vector2(FlamePerlin((st.Time+11f)*.2f)*2f-1f,FlamePerlin((st.Time+27f)*.2f)*2f-1f)*10f;
        for(int i=0;i<12;i++)
        {
            Vector2 up=Vector2.UnitY*target15.Length()*(1f-st.Intensity[i]*.9f)*(.3f+st.Intensity[i]*.7f);
            Vector2 towards=target15*(st.Intensity[i]*st.Intensity[i]);Vector2 a=towards*(2.1f-st.Intensity[i]);towards*=1f-st.Intensity[i];Vector2 b=a*.8f+up;
            float q=QuadOut(i/12f),den=Math.Max(.001f,target15.Length()),perc=Math.Clamp((q-(towards.Length()/den+.001f))/(1.001f-(towards.Length()/den+.001f)),0f,1f);
            Vector2 np=Vector2.Lerp(a,b,QuadIn(perc)*(1f-down))*q;
            np=Vector2.Lerp(np,st.LastPos[i],QuadOut(perc)*(.9f+(.5f-MathF.Abs(st.Intensity[i]-.5f))*.05f)*(1f-down));st.Pos[i]=np;
        }
        for(int i=0;i<12;i++)st.Perp[i]=FlamePerp(st.Pos,i);
        for(int i=0;i<12;i++){st.LastScale[i]=st.Scale[i];st.Scale[i]=Math.Min(FlameIntersectionRadius(st.Pos,st.Perp,i)*.9f,10f+20f*(i/11f)*st.Temperature[i]+(10f+10f*st.Temperature[i])*st.Intensity[i])*width*cycleFade;}
        for(int i=1;i<11;i++){st.LastScale[i]=st.Scale[i];st.Scale[i]=(st.Scale[i]+st.Scale[i-1]+st.Scale[i+1])*.33333f;}
        for(int i=2;i<10;i++){st.LastScale[i]=st.Scale[i];st.Scale[i]=(st.Scale[i]+st.Scale[i-1]+st.Scale[i+1]+st.Scale[i-2]+st.Scale[i+2])*.2f;}
        if(ia.Equals("None",StringComparison.OrdinalIgnoreCase)){for(int i=10;i>=0;i--)st.Intensity[i+1]=st.Intensity[i];st.Intensity[0]=intensity*cycleFade;}
        else{for(int i=10;i>=0;i--)st.Intensity[i+1]=Lerp(st.Intensity[i+1],st.Intensity[i],.5f);st.Intensity[0]=Lerp(iMin,iMax,FlameAnim(ia,st.Time*FieldFloat(o,"intensityAnimSpeed",.5f)+FieldFloat(o,"intensityAnimOffset",0)))*intensity*cycleFade;}
        if(link){Array.Copy(st.Intensity,st.Temperature,12);}
        else if(ta.Equals("None",StringComparison.OrdinalIgnoreCase)){for(int i=10;i>=0;i--)st.Temperature[i+1]=st.Temperature[i];st.Temperature[0]=temperature*cycleFade;}
        else{for(int i=10;i>=0;i--)st.Temperature[i+1]=Lerp(st.Temperature[i+1],st.Temperature[i],.5f);st.Temperature[0]=Lerp(tMin,tMax,FlameAnim(ta,st.Time*FieldFloat(o,"temperatureAnimSpeed",.5f)+FieldFloat(o,"temperatureAnimOffset",0)))*temperature*cycleFade;}
        st.Downwards=InverseLerp(.5f,.8f,Vector2.Dot(SafeNorm(target),-Vector2.UnitY))*intensity;
        st.Time+=.15f;
    }

    private void RenderFlameJetForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        if(!flameJetStates.TryGetValue(o,out var st))
        {
            st=new FlameJetRuntime{Rng=unchecked((uint)(o.Pos.GetHashCode()^0xF1A4E)),IndividualOffset=Hash01((int)o.Pos.X,(int)o.Pos.Y)};
            flameJetStates[o]=st;
        }
        double now=ObjectRuntimeTime(o,atmosphere);
        if(st.LastTime<0)st.LastTime=now;
        st.Carry+=Math.Clamp(now-st.LastTime,0,.25);
        st.LastTime=now;
        string active=FieldString(o,"activeDuring","Always");
        int guard=0;
        while(st.Carry>=.025&&guard++<12){TickFlameJet(st,o,1f);st.Carry-=.025;}
        float ts=(float)Math.Clamp(st.Carry/.025,0,1);
        Vector2 origin=o.Pos;

        // FlameJet.cs constructs one 36-vertex TriangleMesh (3 verts x 12 jet points)
        // and 4 triangles between each adjacent pair.  Both body and Bloom mesh use the
        // same UV/color data; only the perpendicular radius differs (x1.0 vs x1.4).
        var body=new List<Pass3Vertex>(36);
        var glow=new List<Pass3Vertex>(36);
        var inds=new List<ushort>(44*3);
        for(int i=0;i<12;i++)
        {
            float x=i/11f;
            Vector2 p=origin+Vector2.Lerp(st.LastPos[i],st.Pos[i],ts);
            Vector2 side=Vector2.Lerp(st.LastPerp[i]*st.LastScale[i],st.Perp[i]*st.Scale[i],ts);
            Vector4 vc=new(st.Intensity[i],st.Temperature[i],st.IndividualOffset,1f);
            int b=i*3;
            body.Add(P3V(p+side,new Vector2(x,0),vc,(p+side)/20f,camX,camY,W,H));
            body.Add(P3V(p,new Vector2(x,.5f),vc,p/20f,camX,camY,W,H));
            body.Add(P3V(p-side,new Vector2(x,1),vc,(p-side)/20f,camX,camY,W,H));
            glow.Add(P3V(p+side*1.4f,new Vector2(x,0),vc,(p+side*1.4f)/20f,camX,camY,W,H));
            glow.Add(P3V(p,new Vector2(x,.5f),vc,p/20f,camX,camY,W,H));
            glow.Add(P3V(p-side*1.4f,new Vector2(x,1),vc,(p-side*1.4f)/20f,camX,camY,W,H));
            if(i<11)
            {
                ushort a=(ushort)b;
                inds.Add(a);inds.Add((ushort)(a+1));inds.Add((ushort)(a+3));
                inds.Add((ushort)(a+3));inds.Add((ushort)(a+1));inds.Add((ushort)(a+4));
                inds.Add((ushort)(a+1));inds.Add((ushort)(a+2));inds.Add((ushort)(a+4));
                inds.Add((ushort)(a+4));inds.Add((ushort)(a+2));inds.Add((ushort)(a+5));
            }
        }
        float rain=ObjectShaderTime(o,atmosphere);
        DrawPass3Mesh(cl,body,inds,2,extraWhiteView,rain,Vector4.Zero,false,W,H);

        // FlameJetGlow.shader owns a Unity GrabPass in the Bloom container.  That GrabPass is
        // taken AFTER the Midground FlameJet body has already rendered.  Using the camera's
        // older pre-object grab here makes the glow alpha-blend an old copy of the room over
        // the fire, which looks like the background is showing through/on top of the flame.
        // Snapshot the live framebuffer at the same point as Unity before running the literal
        // FlameJetGlow shader port.  Transparent pixels then preserve the current framebuffer
        // instead of re-introducing the stale room image.
        RefreshLiveGrab(cl);
        DrawPass3Mesh(cl,glow,inds,3,extraWhiteView,rain,Vector4.Zero,false,W,H,grabOverride:activeCameraBindings?.GrabView);

        int mid=6;
        Vector2 lightJitter=Vector2.Lerp(st.LastLightPos,st.LightPos,ts)*new Vector2(FieldFloat(o,"target.x",0),FieldFloat(o,"target.y",100)).Length()/500f;
        Vector2 midJet=origin+Vector2.Lerp(st.LastPos[mid],st.Pos[mid],ts);
        float midScale=Lerp(st.LastScale[mid],st.Scale[mid],ts);
        Vector2 lightPos=midJet+lightJitter*(midScale*.1f);
        float alpha=Math.Min(st.Temperature[mid],Math.Max(0,st.Temperature[mid]-.3f)*5f);
        float radius=new Vector2(FieldFloat(o,"target.x",0),FieldFloat(o,"target.y",100)).Length()*.12f*(.5f+st.Intensity[mid]*.5f);
        Vector4 flameLight=new(.82f,.365f,.106f,1f);
        RenderExplicitLight(cl,lightPos,Math.Max(1,radius),flameLight,alpha,camX,camY,W,H,false);
        RenderExplicitLight(cl,lightPos,Math.Max(1,radius),flameLight,alpha,camX,camY,W,H,false);
        RenderExplicitLight(cl,lightPos,Math.Max(1,radius*.5f),new Vector4(1f,.906f,.631f,1f),alpha,camX,camY,W,H,false);

        // sprite[5] HeatDistortion is a separate GrabShaders sprite centered on the middle jet.
        // It also owns a GrabPass, so refresh again after body/glow/lights instead of sampling
        // the older room snapshot.  Pass3 kind 10 remains the supplied HeatDistortion shader.
        RefreshLiveGrab(cl);
        Vector2 heatPos=midJet;
        float heatSize=Math.Max(1,radius*.5f*16f);
        DrawPass3Quad(cl,heatPos,heatSize,heatSize,0,new Vector4(0,0,0,alpha*.5f),10,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,.5f,.2f,activeCameraBindings?.GrabView);

        RuntimeObjectLog.WriteOnceInterpolated("RENDER","FlameJet",o.DataClass,o.Representation,$"0.3.196 FORCED-LIVE FlameJet.cs + supplied FlameJet/FlameJetGlow/HeatDistortion ShaderLab: exact live GrabPass snapshots now occur after the Midground body for FlameJetGlow and again at GrabShaders for HeatDistortion, preventing a stale room grab from being alpha-blended over the fire; LevelTex/Grab Y-space, geometry, target, 12x3 topology/UV/vertex colors, lights and animation unchanged; activeDuring={active} is force-previewed; target={FieldFloat(o,"target.x",0):0.##},{FieldFloat(o,"target.y",100):0.##}");
    }


    private void RenderOESphereForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,byte[] paletteBytes,RuntimeAtmosphereLayer atmosphere)
    {
        // MoreSlugcats.OEsphere.DrawSprites(): num=rad/8, Futile_White is 16x16, so the
        // resulting world diameters are rad*2, rad*2*(227*e/215), and rad*8.
        float rad=Math.Max(1,o.Handle.Length());
        float dep=Math.Clamp(FieldFloat(o,"depth",0),0,30)/30f;
        float li=Math.Clamp(FieldFloat(o,"lIntensity",1),0,1);
        Vector2 p=o.Pos+new Vector2(.5f,.5f);
        float rain=(float)(atmosphere?.ShaderRainTime??0);
        float fog=ComputeFogAmountFromPaletteBytes(paletteBytes);
        float topScale=227f*MathF.E/215f;
        DrawPass3Quad(cl,p,rad*2f,rad*2f,0,new Vector4(1,1,1,dep),17,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,.5f,.5f);
        DrawPass3Quad(cl,p,rad*2f*topScale,rad*2f*topScale,0,new Vector4(1,1,1,dep),18,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,.5f,.5f);
        // OESphereLight.shader is explicitly Blend One One. p1.x carries the vanilla _fogAmount.
        DrawPass3Quad(cl,p,rad*8f,rad*8f,0,new Vector4(li,1,1,dep),19,extraWhiteView,rain,new Vector4(fog,0,0,0),camX,camY,W,H,false,.5f,.5f,null,true);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","OEsphere",o.DataClass,o.Representation,$"0.3.104 OEsphere Assembly+shader port: DrawSprites scales/colors plus full OESphereLight depth/shadow/highlight/palette/creature-mask propagation and exact Blend One One; depth={dep*30f:0}, light={li:0.###}");
    }

    private static bool TryCircleCenter(Vector2 a,Vector2 b,Vector2 c,out Vector2 center)
    {
        float d=2f*(a.X*(b.Y-c.Y)+b.X*(c.Y-a.Y)+c.X*(a.Y-b.Y));if(MathF.Abs(d)<.0001f){center=(a+c)*.5f;return false;}
        float aa=a.LengthSquared(),bb=b.LengthSquared(),cc=c.LengthSquared();center=new Vector2((aa*(b.Y-c.Y)+bb*(c.Y-a.Y)+cc*(a.Y-b.Y))/d,(aa*(c.X-b.X)+bb*(a.X-c.X)+cc*(b.X-a.X))/d);return true;
    }
    private static float SignedDeg(Vector2 a,Vector2 b)=>MathF.Atan2(a.X*b.Y-a.Y*b.X,Vector2.Dot(a,b))*180f/MathF.PI;
    private void RenderAetherRainbowForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        // AetherRainbowRepresentation writes Start/Arch/End Handle.pos directly into Data with no
        // coordinate inversion. AetherRainbow.UpdateEdgePos() consumes those same vectors verbatim.
        Vector2 basePos=o.Pos,start=new(FieldFloat(o,"start.x",-100),FieldFloat(o,"start.y",0)),arch=new(FieldFloat(o,"arch.x",0),FieldFloat(o,"arch.y",100)),end=new(FieldFloat(o,"end.x",100),FieldFloat(o,"end.y",0));
        TryCircleCenter(start,arch,end,out var center);Vector2 sv=start-center,av=arch-center,ev=end-center;
        float n1=SignedDeg(av,sv),n2=SignedDeg(ev,av);if(n1<0)n1+=360;if(n2<0)n2+=360;float total=n1+n2;bool concave=total>360;if(concave){n1=360-n1;n2=360-n2;total=n1+n2;}float step=(concave?-1:1)*total/64f,archPoint=Math.Clamp(n1/Math.Max(.0001f,total),.0001f,.9999f);
        float width=FieldFloat(o,"width",.1f),specterScale=FieldFloat(o,"specterScale",1f),specterOffset=FieldFloat(o,"specterOffset",.5f),fade=FieldFloat(o,"fade",0),opacity=FieldFloat(o,"opacity",1),depth=FieldFloat(o,"depth",.1428f),grain=FieldFloat(o,"grain",0),sd=FieldFloat(o,"startDepth",0),ad=FieldFloat(o,"archDepth",0),ed=FieldFloat(o,"endDepth",0),sw=FieldFloat(o,"startWidth",0),aw=FieldFloat(o,"archWidth",0),ew=FieldFloat(o,"endWidth",0);bool fadeArch=FieldBool(o,"fadeToArch",true);
        // RWCustom.Custom.rotateVectorDeg() multiplies degrees by -PI/180. Using the ordinary
        // mathematical +degree rotation makes the arc travel around the opposite side of the
        // circumcircle, which is why the RVE gizmo appeared to invert/twist around the Arch point.
        var edge=new Vector2[65];edge[0]=start;edge[64]=end;for(int i=1;i<64;i++)edge[i]=center+RwRotate(sv,step*i);
        var vv=new List<Pass3Vertex>(65*13);var ii=new List<ushort>(64*12*6);
        float Triangle(float x)=>x<archPoint?x/archPoint:(1-x)/(1-archPoint);
        for(int i=0;i<=64;i++)
        {
            float ln=i/64f,v=Triangle(ln),ease=v*(2-v);Vector2 rr=edge[i]-center;float half=Math.Clamp((width+Lerp(sw,ew,ln)+ease*aw)*600f,0,rr.Length());Vector2 inner=edge[i]-SafeNorm(rr)*half,outer=edge[i]+SafeNorm(rr)*half;
            Vector2 ua=new(ln,-.5f*specterScale+(specterOffset-.5f)),ub=new(ln,.5f*specterScale+(specterOffset-.5f));if(concave)(ua,ub)=(ub,ua);
            float b=Math.Clamp((fadeArch?v:1-MathF.Abs((ln-.5f)*2))/(fade+.01f),0,1);
            for(int j=0;j<=12;j++)
            {
                float wn=j/12f;Vector2 local=Vector2.Lerp(inner,outer,wn),world=basePos+local,uv=Vector2.Lerp(ua,ub,wn);float edgeAlpha=Math.Clamp((.5f-MathF.Abs(wn-.5f))/.2f,0,1);float alpha=edgeAlpha*b*opacity;
                Vector4 col=new(grain,depth+Lerp(sd,ed,ln)+ease*ad,0,alpha);vv.Add(P3V(world,uv,col,world/20f,camX,camY,W,H));
            }
        }
        for(int i=0;i<64;i++)for(int j=0;j<12;j++)
        {
            ushort a=(ushort)(i*13+j),b=(ushort)(a+1),c=(ushort)((i+1)*13+j),d=(ushort)(c+1);ii.Add(a);ii.Add(b);ii.Add(c);ii.Add(b);ii.Add(d);ii.Add(c);
        }
        if(aetherRainbowAsset?.View!=null)DrawPass3Mesh(cl,vv,ii,4,aetherRainbowAsset.View,(float)(atmosphere?.ShaderRainTime??0),Vector4.Zero,false,W,H);
        else RuntimeObjectLog.WriteOnce("SKIP","AetherRainbow","Resources/Atlases/Rainbow","AetherRainbow.cs","Rainbow Texture2D was not decoded from RainWorld resources.assets; exact shader draw skipped instead of inventing a spectrum.");
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","AetherRainbow",o.DataClass,o.Representation,$"0.3.104 AetherRainbow Assembly-exact handle geometry: start/arch/end are consumed with their serialized Y unchanged and edge rotation uses RWCustom.Custom.rotateVectorDeg sign; LevelTex/Grab Y-space fix from 0.3.102 preserved. depth={depth:0.###}, start/arch/endDepth={sd:0.###}/{ad:0.###}/{ed:0.###}");
    }

    private static Vector4 WallPaletteColor(string name,byte[] p)
    {
        if(name.Equals("BlackColor",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,2,7);
        if(name.Equals("WaterColor1",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,4,7);
        if(name.Equals("WaterColor2",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,5,7);
        if(name.Equals("WaterSurfaceColor1",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,6,7);
        if(name.Equals("WaterSurfaceColor2",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,7,7);
        if(name.Equals("WaterShineColor",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,8,7);
        if(name.Equals("FogColor",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,1,7);
        if(name.Equals("ShortCutSymbol",StringComparison.OrdinalIgnoreCase))return PalettePixel(p,13,7);
        return PalettePixel(p,0,7); // SkyColor
    }
    private void RenderWallLightForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,byte[] paletteBytes,RuntimeAtmosphereLayer atmosphere)
    {
        Vector2 pos=o.Pos;
        Vector2 up=new(FieldFloat(o,"up.x",0),FieldFloat(o,"up.y",100));
        Vector2 right=new(FieldFloat(o,"right.x",100),FieldFloat(o,"right.y",0));
        Vector2 one=new(FieldFloat(o,"one.x",100),FieldFloat(o,"one.y",100));
        float value=Math.Clamp(FieldFloat(o,"value",1),0,1),sat=Math.Clamp(FieldFloat(o,"saturation",.5f),0,1),hue=FieldFloat(o,"hue",0);
        bool usePal=FieldBool(o,"usePalette",false),brightWater=FieldBool(o,"useBrightestWaterColor",false),flat=FieldBool(o,"flat",false);
        string colorName=FieldString(o,"colorName","SkyColor"),shadow=FieldString(o,"shadowType","Soft"),active=FieldString(o,"activeDuring","Always");

        Vector4 col;
        if(usePal)
        {
            col=WallPaletteColor(colorName,paletteBytes);
            if(brightWater)
            {
                var cc=new[]{PalettePixel(paletteBytes,4,7),PalettePixel(paletteBytes,5,7),PalettePixel(paletteBytes,6,7),PalettePixel(paletteBytes,7,7)};
                col=cc.OrderByDescending(c=>c.X*.3f+c.Y*.589f+c.Z*.11f).First();
            }
            if(!flat)col*=value;
        }
        else col=Hsl(hue,sat,value*.5f);
        float orientation=(MathF.Atan2(right.X,right.Y)+MathF.PI)/(MathF.PI*2f);
        col.W=flat?value:orientation;

        // Exact TriangleMesh.GridTriangles(8,8): 9 x 9 shared vertices.
        var vv=new List<Pass3Vertex>(81);
        var ii=new List<ushort>(8*8*6);
        for(int x=0;x<=8;x++)
        {
            float tx=x/8f;
            Vector2 a=Vector2.Lerp(Vector2.Lerp(Vector2.Zero,up,-.05f),Vector2.Lerp(right,one,-.05f),tx);
            Vector2 b=Vector2.Lerp(up,one,Lerp(-.3f,1.3f,tx));
            for(int y=0;y<=8;y++)
            {
                float ty=y/8f;
                Vector2 world=pos+Vector2.Lerp(a,b,ty);
                vv.Add(P3V(world,new Vector2(tx,ty),col,world/20f,camX,camY,W,H));
            }
        }
        for(int x=0;x<8;x++)for(int y=0;y<8;y++)
        {
            ushort a=(ushort)(x*9+y),b=(ushort)(a+1),c=(ushort)((x+1)*9+y),d=(ushort)(c+1);
            ii.Add(a);ii.Add(b);ii.Add(c);ii.Add(b);ii.Add(d);ii.Add(c);
        }
        bool soft=!shadow.Equals("Hard",StringComparison.OrdinalIgnoreCase);
        bool staticNoise=shadow.Equals("Soft static",StringComparison.OrdinalIgnoreCase);
        bool softEdge=false; // Placed WallLightData has no softEdge; that keyword is used by ARZapper, not this object.
        float rain=(float)(atmosphere?.ShaderRainTime??0);
        Vector4 flags=new(soft?1:0,staticNoise?1:0,softEdge?1:0,0);
        if(flat)
        {
            DrawPass3Mesh(cl,vv,ii,6,extraWhiteView,rain,flags,false,W,H);
            DrawPass3Mesh(cl,vv,ii,11,extraWhiteView,rain,flags,false,W,H,oneOne:true);
        }
        else DrawPass3Mesh(cl,vv,ii,5,extraWhiteView,rain,flags,false,W,H,grabOverride:neutralGrabView,oneOne:true);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","WallLight",o.DataClass,o.Representation,$"0.3.98 FORCED-LIVE WallLight.cs + supplied WallLight/WallLightFlat ShaderLab: exact 8x8 mesh/UV/color/orientation, palette/HSL, brightest-water color, Hard/Soft/SoftStatic and flat two-pass blend. Root is current gizmo o.Pos. activeDuring={active} forced fade=1");
    }



    // Runtime-only WallLight path used by Watcher.WaterSurfaceLightSpawner. The spawner creates
    // WallLightData directly (no PlacedObject/RawData), so route those exact quads through the
    // same WallLight / WallLightFlat shader meshes used by authored WallLight objects.
    private void RenderRuntimeWallLight(CommandList cl,Vector2 pos,Vector2 up,Vector2 right,Vector2 one,float value,bool flat,string colorName,float camX,float camY,int W,int H,byte[] paletteBytes,RuntimeAtmosphereLayer atmosphere)
    {
        value=Math.Clamp(value,0f,1f);
        Vector4 col=WallPaletteColor(colorName,paletteBytes);
        if(!flat)col*=value;
        float orientation=(MathF.Atan2(right.X,right.Y)+MathF.PI)/(MathF.PI*2f);
        col.W=flat?value:orientation;
        var vv=new List<Pass3Vertex>(81);var ii=new List<ushort>(8*8*6);
        for(int x=0;x<=8;x++)
        {
            float tx=x/8f;
            Vector2 a=Vector2.Lerp(Vector2.Lerp(Vector2.Zero,up,-.05f),Vector2.Lerp(right,one,-.05f),tx);
            Vector2 b=Vector2.Lerp(up,one,Lerp(-.3f,1.3f,tx));
            for(int y=0;y<=8;y++){float ty=y/8f;Vector2 world=pos+Vector2.Lerp(a,b,ty);vv.Add(P3V(world,new Vector2(tx,ty),col,world/20f,camX,camY,W,H));}
        }
        for(int x=0;x<8;x++)for(int y=0;y<8;y++){ushort a=(ushort)(x*9+y),b=(ushort)(a+1),c=(ushort)((x+1)*9+y),d=(ushort)(c+1);ii.Add(a);ii.Add(b);ii.Add(c);ii.Add(b);ii.Add(d);ii.Add(c);}
        float rain=(float)(atmosphere?.ShaderRainTime??0);Vector4 flags=new(1,0,0,0);
        if(flat){DrawPass3Mesh(cl,vv,ii,6,extraWhiteView,rain,flags,false,W,H);DrawPass3Mesh(cl,vv,ii,11,extraWhiteView,rain,flags,false,W,H,oneOne:true);}
        else DrawPass3Mesh(cl,vv,ii,5,extraWhiteView,rain,flags,false,W,H,grabOverride:neutralGrabView,oneOne:true);
    }

    private readonly struct BrainEdge
    {
        public readonly Vector2 Start,End,Normal;
        public BrainEdge(Vector2 start,Vector2 end,Vector2 normal){Start=start;End=end;Normal=normal;}
    }
    private static List<BrainEdge> FindBrainMoldEdges(LevelDocument doc,Func<Vector2,bool> affected)
    {
        var edges=new List<BrainEdge>();
        bool Solid(int x,int y)=>TerrainType(doc,x,y)==1;
        bool AffectedTile(int x,int y)=>RainWorldRoomSpace.RuntimeTileInBounds(doc,x,y)&&affected(new Vector2(x*20+10,y*20+10));
        // SharedPhysics.FindEdges cardinal runs, merged so endpoint fade happens only at real run ends.
        for(int y=0;y<RainWorldRoomSpace.RuntimeHeight(doc);y++)
        {
            for(int normalSign=-1;normalSign<=1;normalSign+=2)
            {
                int x=0;while(x<RainWorldRoomSpace.RuntimeWidth(doc))
                {
                    int ny=y+normalSign;bool ok=Solid(x,y)&&!Solid(x,ny)&&AffectedTile(x,y);if(!ok){x++;continue;}
                    int start=x;while(x<RainWorldRoomSpace.RuntimeWidth(doc)&&Solid(x,y)&&!Solid(x,ny)&&AffectedTile(x,y))x++;
                    float lineY=(normalSign>0?y+1:y)*20f;Vector2 n=new(0,normalSign);
                    edges.Add(new BrainEdge(new Vector2(start*20f,lineY),new Vector2(x*20f,lineY),n));
                }
            }
        }
        for(int x=0;x<RainWorldRoomSpace.RuntimeWidth(doc);x++)
        {
            for(int normalSign=-1;normalSign<=1;normalSign+=2)
            {
                int y=0;while(y<RainWorldRoomSpace.RuntimeHeight(doc))
                {
                    int nx=x+normalSign;bool ok=Solid(x,y)&&!Solid(nx,y)&&AffectedTile(x,y);if(!ok){y++;continue;}
                    int start=y;while(y<RainWorldRoomSpace.RuntimeHeight(doc)&&Solid(x,y)&&!Solid(x+normalSign,y)&&AffectedTile(x,y))y++;
                    float lineX=(normalSign>0?x+1:x)*20f;Vector2 n=new(normalSign,0);
                    edges.Add(new BrainEdge(new Vector2(lineX,start*20f),new Vector2(lineX,y*20f),n));
                }
            }
        }
        // Slope runs. LevelDocument terrain 2..5 are the four Rain World slope orientations.
        var seen=new HashSet<(int,int,int)>();
        for(int y=0;y<RainWorldRoomSpace.RuntimeHeight(doc);y++)for(int x=0;x<RainWorldRoomSpace.RuntimeWidth(doc);x++)
        {
            int t=TerrainType(doc,x,y);if(t<2||t>5||!AffectedTile(x,y)||seen.Contains((x,y,t)))continue;
            int sx=(t==2||t==5)?1:1,sy=(t==2||t==5)?-1:1;
            int bx=x,by=y;while(TerrainType(doc,bx-sx,by-sy)==t&&AffectedTile(bx-sx,by-sy)){bx-=sx;by-=sy;}
            int ex=bx,ey=by;while(TerrainType(doc,ex,ey)==t&&AffectedTile(ex,ey)){seen.Add((ex,ey,t));ex+=sx;ey+=sy;}
            Vector2 start,end,n;
            if(t==2||t==5){start=new Vector2(bx*20f,(by+1)*20f);end=new Vector2(ex*20f,(ey+1)*20f);n=t==2?SafeNorm(new Vector2(1,1)):SafeNorm(new Vector2(-1,-1));}
            else{start=new Vector2(bx*20f,by*20f);end=new Vector2(ex*20f,ey*20f);n=t==3?SafeNorm(new Vector2(-1,1)):SafeNorm(new Vector2(1,-1));}
            if(Vector2.DistanceSquared(start,end)>1)edges.Add(new BrainEdge(start,end,n));
        }
        return edges;
    }
    private void RenderBrainMoldForced(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance owner,float camX,float camY,int W,int H,byte[] paletteBytes)
    {
        var spots=IntegratedDevToolsRuntime.GetObjects("BrainMold");IntegratedDevToolsState.ObjectInstance firstSpot=null;
        for(int i=0;i<spots.Count;i++)if(PreviewObjectVisible(spots[i])){firstSpot=spots[i];break;}
        if(firstSpot==null||!ReferenceEquals(owner,firstSpot))return;
        float Factor(Vector2 p){float b=0;for(int i=0;i<spots.Count;i++){var spot=spots[i];if(!PreviewObjectVisible(spot))continue;float r=Math.Max(1,spot.Handle.Length());b=Math.Max(b,InverseLerp(r,0,Vector2.Distance(p,spot.Pos)));}return b;}
        var edges=FindBrainMoldEdges(doc,p=>Factor(p)>0);
        var vv=new List<Pass3Vertex>();var ii=new List<ushort>();
        foreach(var edge in edges)
        {
            float length=Vector2.Distance(edge.Start,edge.End);int count=Math.Max(1,(int)MathF.Round(length/20f*2f));
            Vector2 normal=edge.Normal,tangent=SafeNorm(edge.End-edge.Start),perp=Perp(normal);
            var heights=new float[count+1];var factors=new float[count+1];
            for(int k=0;k<=count;k++)
            {
                float t=k/(float)count,val=Math.Min(t*length,(1-t)*length);Vector2 pos=Vector2.Lerp(edge.Start,edge.End,t);float fct=Factor(pos);factors[k]=fct;
                float target=(MathF.Pow(fct,.65f)*30f+3f)*MathF.Sqrt(Math.Max(0,PerlinNoise(pos.X/50f,pos.Y/50f)))*Lerp(.25f,1f,Math.Clamp(val/30f,0,1));heights[k]=target;
            }
            int first=vv.Count;
            for(int ext=-1;ext<=count+1;ext++)
            {
                int k=Math.Clamp(ext,0,count);Vector2 pos=Vector2.Lerp(edge.Start,edge.End,k/(float)count);float h=heights[k],depth=MathF.Pow(factors[k],.5f)*30f+15f;
                if(ext==-1)pos+=perp*h;else if(ext==count+1)pos-=perp*h;
                Vector2[] wp={pos-normal*depth,pos,pos+normal*h};
                float ux=ext==-1?0f:ext==count+1?1f:.5f;
                for(int row=0;row<3;row++)vv.Add(P3V(wp[row],new Vector2(ux,row*.5f),Vector4.One,wp[row]/20f,camX,camY,W,H));
            }
            // BrainMold.EdgeGraphic.CreateMesh: four triangles for every strip between 3-vertex columns.
            int strips=count+2;
            for(int k=0;k<strips;k++)
            {
                int a=first+k*3,b=a+3;
                ii.Add((ushort)a);ii.Add((ushort)(a+1));ii.Add((ushort)b);
                ii.Add((ushort)b);ii.Add((ushort)(a+1));ii.Add((ushort)(b+1));
                ii.Add((ushort)(a+1));ii.Add((ushort)(a+2));ii.Add((ushort)(b+1));
                ii.Add((ushort)(b+1));ii.Add((ushort)(a+2));ii.Add((ushort)(b+2));
            }
        }
        if(vv.Count>0&&brainMatterAsset?.View!=null)DrawPass3Mesh(cl,vv,ii,1,brainMatterAsset.View,0,Vector4.Zero,false,W,H);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","BrainMold","PlacedObject.ResizableObjectData","BrainMold.cs + BrainMold.shader",$"0.3.98 FORCED-LIVE source shader: room-global spots={spots.Count}, merged terrain edges, 2 segments/tile, exact 3-row EdgeGraphic mesh, worldPos=CoordToColor(pos), brainmatter sampling and palette(0,0)->palette(31,3); edges={edges.Count}. Creature depression waits for creature Preview.");
    }

    private static void AddJaggedBolt(List<ColorVertex> v,List<ushort> ind,Vector2 a,Vector2 b,float width,Vector4 col,uint seed,float camX,float camY,int W,int H)
    {
        uint rng=seed;Vector2 last=a;Vector2 dir=SafeNorm(b-a),n=Perp(dir);for(int i=1;i<=14;i++){float t=i/14f;Vector2 p=Vector2.Lerp(a,b,t)+(i==14?Vector2.Zero:n*Rand(ref rng,-18,18)*(1-MathF.Abs(t*2-1)*.55f));float w0=width*(1-t*.55f);AddRibbon(v,ind,last,p,w0,w0,col,camX,camY,W,H);last=p;}
    }
    private void RenderSKLightningRodForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        // Watcher.SKLightningRod.Update returns immediately while room.lethalThunderStorm is null.
        // Room.Loaded creates lethalThunderStorm from EFFECT PRESENCE, not from amount > 0.
        var fx=IntegratedDevToolsRuntime.GetEffect("SKLightning");
        if(fx==null)
        {
            RuntimeObjectLog.WriteOnce("DEPENDENCY-INERT","SKLightningRod",o.DataClass,o.Representation,"0.3.312 source dependency: Watcher.SKLightningRod.Update is inert until the room has the SKLightning RoomEffect / lethalThunderStorm. SKLightningHue alone does not create lightning.");
            return;
        }
        if(!rodStates.TryGetValue(o,out var st)){st=new RodRuntime{Rng=unchecked((uint)o.Pos.GetHashCode()) ^ 0x51A9u};rodStates[o]=st;}double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now;st.Carry+=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;while(st.Carry>=.025){st.Tick++;if(st.Tick>440)st.Tick=330;st.Carry-=.025;}
        float safe=Math.Max(1,o.Handle.Length()),phase=Math.Clamp((st.Tick-330)/110f,0,1);float amount=fx.Amount;Vector4 col=Hsl((IntegratedDevToolsRuntime.GetEffect("SKLightningHue")?.Amount??.535f),1f,.5f);var v=new List<ColorVertex>();var ii=new List<ushort>();
        if(st.Tick<400){float r=Lerp(safe*.2f,safe,phase);AddEllipse(v,ii,o.Pos,r,r,0,new Vector4(col.X,col.Y,col.Z,.04f+.12f*phase),camX,camY,W,H,28);}else{Vector2 top=new(o.Pos.X,o.Pos.Y+Math.Max(H,900)+300);AddJaggedBolt(v,ii,top,o.Pos,6f,new Vector4(col.X,col.Y,col.Z,.85f),unchecked(st.Rng+(uint)st.Tick),camX,camY,W,H);AddEllipse(v,ii,o.Pos,35,35,0,new Vector4(1,1,1,.65f),camX,camY,W,H,20);}DrawShapes(cl,v,ii);if(st.Tick>=400)RenderExplicitLight(cl,o.Pos,Math.Max(80,safe*.9f),new Vector4(col.X,col.Y,col.Z,1),.8f,camX,camY,W,H,false);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","SKLightningRod",o.DataClass,o.Representation,$"0.3.312 FORCED-LIVE dependency-correct SKLightningRod downstream LightningMaker visualization: active only when SKLightning effect exists (matching lethalThunderStorm presence); safeRadius={safe:0.##}; vanilla Strike(pos,0,1,100,0,400), buildup then bolt; SKLightning amount={amount:0.###}; SKLightningHue uses effect amount or source default .535. Gameplay safePlaces/lethality not simulated in standalone Preview; shader SKLightning semantic bolt used");
    }

    private void RenderUrbanLifeForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,int cam,float camX,float camY,int W,int H,byte[] paletteBytes,int urbanIndex,RuntimeAtmosphereLayer atmosphere)
    {
        TextureView urbanMask=currentUrbanMaskView??neutralGrabView;
        if(urbanMask==null)return;
        Vector2 basePos=o.Pos,ul=new(FieldFloat(o,"upLeft.x",-100),FieldFloat(o,"upLeft.y",100)),dr=new(FieldFloat(o,"downRight.x",100),FieldFloat(o,"downRight.y",-100)),dir=new(FieldFloat(o,"direction.x",0),FieldFloat(o,"direction.y",-150));float scale=FieldFloat(o,"scale",10),intensity=Math.Clamp(FieldFloat(o,"intensity",.1f),0,1),nl=Math.Clamp(FieldFloat(o,"nLayers",.5f),0,1);bool shadow=FieldBool(o,"isShadow",false);int n=Math.Max(1,(int)(nl*100));float num=(n+n*.5f+1f)/n;Vector2 screenOffset=Vector2.Zero;string offs=FieldString(o,"perScreenOffset","");if(!string.IsNullOrEmpty(offs)){var ar=offs.Split('|');if(cam>=0&&cam<ar.Length){var xy=ar[cam].Split('v');if(xy.Length>=2&&float.TryParse(xy[0],NumberStyles.Any,CultureInfo.InvariantCulture,out var ox)&&float.TryParse(xy[1],NumberStyles.Any,CultureInfo.InvariantCulture,out var oy))screenOffset=new(ox,oy);}}
        dir.X=ApplyDepthExact(dir,-30f,camX,camY).X+270f;float variation=Hash01((int)MathF.Round(o.Pos.X),(int)MathF.Round(o.Pos.Y)+urbanIndex*71);
        // Vanilla stores absolute room coordinates in AUrbanLifeCoord because UrbanShadowsGrab is a global MaskSource. RVE has one camera-local target, so subtract camera origin before applying renderScale=.22: pixel-equivalent in this framebuffer.
        const float renderScale=.22f;Vector4 coord=new((ul.Y+basePos.Y-camY)/Math.Max(1,H),(dr.Y+basePos.Y-camY)/Math.Max(1,H),(ul.X+basePos.X-camX)/Math.Max(1,W),(dr.X+basePos.X-camX)/Math.Max(1,W));coord*=renderScale;
        var firstV=new List<Pass3Vertex>();var firstI=new List<ushort>();var restV=new List<Pass3Vertex>();var restI=new List<ushort>();
        for(int layer=0;layer<n;layer++)
        {
            float t=layer/(float)n,a=1f-MathF.Sqrt(Math.Max(0,1f-t*t));Vector2 pos=basePos+dir*(Lerp(a,a*a,.125f)*num)+screenOffset;float sc=1+a*scale*.01f;Vector2 p0=pos+new Vector2(ul.X,dr.Y)*sc,p1=pos+dr*sc,p2=pos+new Vector2(dr.X,ul.Y)*sc,p3=pos+ul*sc;Vector4 c=shadow?new Vector4(a,1f-intensity,urbanIndex/255f,variation):new Vector4(1f-a,intensity,urbanIndex/255f,variation);
            var vv=(layer==0&&!shadow)?firstV:restV;var ii=(layer==0&&!shadow)?firstI:restI;ushort z=(ushort)vv.Count;vv.Add(P3V(p0,new Vector2(0,0),c,p0/20f,camX,camY,W,H));vv.Add(P3V(p1,new Vector2(1,0),c,p1/20f,camX,camY,W,H));vv.Add(P3V(p2,new Vector2(1,1),c,p2/20f,camX,camY,W,H));vv.Add(P3V(p3,new Vector2(0,1),c,p3/20f,camX,camY,W,H));ii.Add(z);ii.Add((ushort)(z+1));ii.Add((ushort)(z+2));ii.Add(z);ii.Add((ushort)(z+2));ii.Add((ushort)(z+3));
        }
        TextureView cloud=cloudTextureAsset?.View??activeCameraBindings?.NoiseView;float rain=(float)ObjectRuntimeTime(o,atmosphere);
        if(firstV.Count>0)DrawPass3Mesh(cl,firstV,firstI,15,urbanMask,rain,coord,true,W,H,cloud);
        if(restV.Count>0)DrawPass3Mesh(cl,restV,restI,shadow?14:13,urbanMask,rain,coord,true,W,H,cloud);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","UrbanLife",o.DataClass,o.Representation,$"0.3.98 FORCED-LIVE UrbanLife.cs + UrbanLife.shader: nLayers={n}, CircEaseIn layer progression, direction/scale/perScreenOffset, exact vertex property encoding, palette(8,5), clouds+dither, UrbanShadows mask 24-tap blur and additive Bloom composition; index={urbanIndex}; shadow={shadow}");
    }

    private static string PickUrbanSprite(ref uint rng,string[] a)=>a[Math.Clamp((int)(Next01(ref rng)*a.Length),0,a.Length-1)];
    private static int UrbanRandInt(ref uint rng,int minInclusive,int maxExclusive)
    {
        if(maxExclusive<=minInclusive)return minInclusive;
        return minInclusive+Math.Clamp((int)(Next01(ref rng)*(maxExclusive-minInclusive)),0,maxExclusive-minInclusive-1);
    }
    private static Vector2 RotateUrban(Vector2 v,float deg)
    {
        float a=deg*MathF.PI/180f,c=MathF.Cos(a),sn=MathF.Sin(a);return new Vector2(v.X*c-v.Y*sn,v.X*sn+v.Y*c);
    }
    private string UrbanPartSprite(string type,ref uint rng)
    {
        if(type=="HelmetBase")return PickUrbanSprite(ref rng,UrbanHelmet);
        if(type=="UpperBody")return PickUrbanSprite(ref rng,UrbanUpper);
        if(type=="LowerBody")return PickUrbanSprite(ref rng,UrbanLower);
        if(type=="UpperArm"||type=="UpperArmAlt")return PickUrbanSprite(ref rng,UrbanUpperArm);
        if(type=="LowerArm"||type=="LowerArmAlt")return PickUrbanSprite(ref rng,UrbanLowerArm);
        if(type=="HelmetDecor"||type=="BodyDecor")return PickUrbanSprite(ref rng,UrbanDecor);
        return "Futile_White";
    }
    private static float UrbanOwnerInfluence(string type)=>type=="HelmetBase" ? .1f : (type=="UpperArm"||type=="UpperArmAlt") ? .2f : (type=="LowerArm"||type=="LowerArmAlt") ? .9f : type=="HangingDecor" ? .1f : 1f;
    private static Vector2 UrbanAttach(string type,ref uint rng)
    {
        if(type=="UpperBody")return new Vector2(0,.2f);if(type=="HelmetBase")return new Vector2(0,.4f);if(type=="UpperArm"||type=="UpperArmAlt")return new Vector2(0,.3f);if(type=="LowerArm"||type=="LowerArmAlt")return new Vector2(0,.4f);
        if(type=="HelmetDecor"||type=="BodyDecor")return new Vector2(-.1f,Rand(ref rng,-.4f,.4f));if(type=="HangingDecor")return new Vector2(0,Rand(ref rng,-.4f,.4f));return Vector2.Zero;
    }
    private static Vector2 UrbanPivot(string type,ref uint rng)
    {
        if(type=="Vehicle")return new Vector2(0,-.1f);if(type=="LowerBody")return new Vector2(0,-.5f);if(type=="UpperBody")return new Vector2(0,-.4f);if(type=="HelmetBase")return new Vector2(.2f,Rand(ref rng,-.3f,-.2f));
        if(type=="UpperArm"||type=="UpperArmAlt")return new Vector2(0,-.4f);if(type=="LowerArm"||type=="LowerArmAlt")return new Vector2(-.4f,0);if(type=="HelmetDecor"||type=="BodyDecor")return new Vector2(0,-.4f);if(type=="HangingDecor")return new Vector2(0,.4f);return Vector2.Zero;
    }
    private static Vector2 UrbanScale(string type,float depth,ref uint rng)
    {
        Vector2 v;
        if(type=="Vehicle")v=new Vector2(5,1.5f)*(25-10*depth);
        else if(type=="LowerBody")v=new Vector2(Rand(ref rng,.8f,1.8f),Rand(ref rng,2,2.8f))*3;
        else if(type=="UpperBody")v=new Vector2(Rand(ref rng,.8f,1.4f),Rand(ref rng,1.6f,2.9f))*3;
        else if(type=="HelmetBase")v=new Vector2(1,Rand(ref rng,1.1f,2))*3.5f;
        else if(type=="UpperArm")v=new Vector2(.8f,2.9f)*1.6f;
        else if(type=="LowerArm")v=new Vector2(2.8f,.8f)*1.6f;
        else if(type=="UpperArmAlt")v=new Vector2(.8f,2.9f)*1.6f*.9f;
        else if(type=="LowerArmAlt")v=new Vector2(2.8f,.8f)*1.6f*.9f;
        else if(type=="HangingDecor")v=new Vector2(.3f,Rand(ref rng,1,4))*Rand(ref rng,1,2);
        else if(type=="HelmetDecor")v=new Vector2(.7f,Rand(ref rng,2,3))*Rand(ref rng,1,2);
        else if(type=="BodyDecor")v=new Vector2(.7f,Rand(ref rng,2.5f,3.5f))*Rand(ref rng,1,2);
        else v=Vector2.One;
        return v*(2-depth*.5f);
    }
    private static float UrbanInitialRotation(string type,ref uint rng)
    {
        if(type=="LowerBody")return Rand(ref rng,1,15);if(type=="UpperBody")return Rand(ref rng,-10,10);if(type=="HelmetBase")return Rand(ref rng,90,115);if(type=="UpperArm"||type=="UpperArmAlt")return 180;if(type=="LowerArm"||type=="LowerArmAlt")return 80;if(type=="HelmetDecor")return Rand(ref rng,-120,-140);if(type=="BodyDecor")return Rand(ref rng,-130,-160);return 0;
    }
    private UrbanPuppetPartRuntime BuildUrbanPart(ref uint rng,string type,UrbanPuppetPartRuntime owner,bool reversed)
    {
        // Exact constructor RNG order: variation first; root depth second; then scale/rotation/pivot/attach/sprite and Grow().
        var p=new UrbanPuppetPartRuntime{Type=type,Owner=owner,Reversed=reversed,Variation=Next01(ref rng)};
        p.Depth=owner!=null?owner.Depth:Next01(ref rng);p.Scale=UrbanScale(type,p.Depth,ref rng);p.InitialRotation=UrbanInitialRotation(type,ref rng);if(owner!=null&&(type=="HelmetDecor"||type=="BodyDecor"))p.InitialRotation+=owner.InitialRotation;p.OwnerRotationInfluence=UrbanOwnerInfluence(type);p.Pivot=UrbanPivot(type,ref rng);p.Attach=UrbanAttach(type,ref rng);p.Sprite=UrbanPartSprite(type,ref rng);
        if(type=="LowerBody")p.Children.Add(BuildUrbanPart(ref rng,"UpperBody",p,reversed));
        else if(type=="UpperBody"){p.Children.Add(BuildUrbanPart(ref rng,"HelmetBase",p,reversed));p.Children.Add(BuildUrbanPart(ref rng,"UpperArmAlt",p,reversed));p.Children.Add(BuildUrbanPart(ref rng,"UpperArm",p,reversed));}
        else if(type=="UpperArm")p.Children.Add(BuildUrbanPart(ref rng,"LowerArm",p,reversed));
        else if(type=="UpperArmAlt")p.Children.Add(BuildUrbanPart(ref rng,"LowerArmAlt",p,reversed));
        string optional=type=="LowerBody"||type=="UpperBody"?"BodyDecor":type=="HelmetBase"?"HelmetDecor":type=="LowerArm"||type=="LowerArmAlt"?"HangingDecor":"";
        if(optional.Length>0){int max=optional=="HangingDecor"?3:5,count=UrbanRandInt(ref rng,0,max);for(int i=0;i<count;i++)p.Children.Add(BuildUrbanPart(ref rng,optional,p,reversed));}
        return p;
    }
    private UrbanWalker NewUrbanWalker(ref uint rng,bool vehicle,bool randomStart,float pathLength)
    {
        bool reverse=Next01(ref rng)>.5f;var w=new UrbanWalker{Vehicle=vehicle,Reverse=reverse};
        w.Puppet=BuildUrbanPart(ref rng,vehicle?"Vehicle":"LowerBody",null,reverse);w.Depth=w.Puppet.Depth;w.Variation=w.Puppet.Variation;
        float factor=pathLength/(vehicle?60000f:3000f);w.Duration=Math.Max(1f,MathF.Floor(Rand(ref rng,900f,1200f)*factor*(1f+w.Depth*.5f)));
        if(randomStart){int max=Math.Max(1,(int)w.Duration);int value=max>200?UrbanRandInt(ref rng,100,max-100):UrbanRandInt(ref rng,0,max);w.Progress=Math.Clamp(value/Math.Max(1f,w.Duration),0f,.999f);}
        w.Step=UrbanRandInt(ref rng,110,150)*(.8f-w.Depth*.2f);return w;
    }
    private static void UpdateUrbanPart(UrbanPuppetPartRuntime p,float phase)
    {
        if(p==null)return;p.Rotation=0;
        if(p.Type=="UpperArm")p.Rotation=MathF.Sin((phase+.35f)*MathF.PI*2)*20;
        else if(p.Type=="UpperArmAlt")p.Rotation=MathF.Sin((phase+.85f)*MathF.PI*2)*20;
        else if(p.Type=="HangingDecor"&&p.Owner?.Type=="LowerArm")p.Rotation=MathF.Sin((phase+.25f)*MathF.PI*2)*20;
        else if(p.Type=="HangingDecor"&&p.Owner?.Type=="LowerArmAlt")p.Rotation=MathF.Sin((phase+.75f)*MathF.PI*2)*20;
        else if(p.Type=="HelmetBase"||p.Type=="HelmetDecor"||p.Type=="BodyDecor")
        {
            float sign=(p.Type=="HelmetDecor"||p.Type=="BodyDecor")?-1:1,num2=MathF.Sin(phase*sign*8*MathF.PI)+1,num3=Math.Max(MathF.Sin((phase+1.0461504f*sign)*sign*4*MathF.PI),0)*sign,num4=p.Owner==null?0:InverseLerp(3.85f,7,p.Owner.Scale.Y);p.Rotation=(MathF.Sin((phase-.062f*num4*sign)*4*MathF.PI)*4+num2*num3)*(.2f+num4*.8f)*sign;
        }
        p.FinalRotation=p.InitialRotation+p.Rotation+(p.Owner?.Rotation??0)*p.OwnerRotationInfluence;
        if(p.Owner!=null)p.Pos=p.Owner.Pos+RotateUrban((p.Attach-p.Owner.Pivot)*p.Owner.Scale*16,p.Owner.FinalRotation);
        foreach(var c in p.Children)UpdateUrbanPart(c,phase);
    }
    private bool DrawUrbanMaskPart(CommandList cl,UrbanPuppetPartRuntime p,float reverseOffset,float camX,float camY,int W,int H)
    {
        if(p==null||spriteDrawCursor>=SpriteDrawSlots)return false;const float rs=.22f;Vector2 pos=p.Pos;if(p.Reversed)pos=new Vector2(-pos.X+reverseOffset,pos.Y);Vector2 center=new(camX+(pos.X-camX)*rs,camY+(pos.Y-camY)*rs);float sx=p.Scale.X*16*rs*(p.Reversed?-1:1),sy=p.Scale.Y*16*rs,rot=p.FinalRotation;
        float alpha=.25f*(1-p.Depth*.75f);float spread=1+p.Depth*6;Vector2[] offsets={Vector2.Zero,new(.1f,0),new(-.1f,0),new(0,.1f),new(0,-.1f),new(-.077f,-.077f),new(-.077f,.077f),new(.077f,-.077f),new(.077f,.077f)};
        bool any=false;
        for(int copy=0;copy<offsets.Length;copy++)
        {
            Vector2 off=offsets[copy]*spread*16*rs;off=RotateUrban(new Vector2(off.X*(p.Reversed?-1:1),off.Y),rot);Vector2 c=center+off;
            if(p.Sprite=="Futile_White")
            {
                Vector2[] local={new(-.5f-p.Pivot.X,-.5f-p.Pivot.Y),new(-.5f-p.Pivot.X,.5f-p.Pivot.Y),new(.5f-p.Pivot.X,.5f-p.Pivot.Y),new(.5f-p.Pivot.X,-.5f-p.Pivot.Y)};var vv=new List<ColorVertex>(4);var ii=new List<ushort>(6);Vector2 T(Vector2 q){q=new Vector2(q.X*sx,q.Y*sy);return RotateUrban(q,rot)+c;}AddQuad(vv,ii,T(local[0]),T(local[3]),T(local[2]),T(local[1]),new Vector4(1,1,1,alpha),camX,camY,W,H);DrawShapes(cl,vv,ii);any=true;continue;
            }
            if(!atlasCache.TryGetLoaded(p.Sprite,out var e)||e?.View==null||!spriteResourceSets.TryGetValue(e.View,out var rsSet))continue;
            // MaskSource uses a unit quad and atlas UVs; source image dimensions never scale the silhouette.
            Vector2[] l={new(-.5f-p.Pivot.X,-.5f-p.Pivot.Y),new(-.5f-p.Pivot.X,.5f-p.Pivot.Y),new(.5f-p.Pivot.X,.5f-p.Pivot.Y),new(.5f-p.Pivot.X,-.5f-p.Pivot.Y)};Vector2[] uv={new(e.U0,e.V0),new(e.U0,e.V1),new(e.U1,e.V1),new(e.U1,e.V0)};TexVertex[] tv=new TexVertex[4];for(int k=0;k<4;k++){Vector2 q=new(l[k].X*sx,l[k].Y*sy);q=RotateUrban(q,rot)+c;tv[k]=new TexVertex(ToClip(q,camX,camY,W,H),uv[k],new Vector4(1,1,1,alpha));}uint vs=(uint)(spriteDrawCursor++*4);cl.UpdateBuffer(texVb,vs*(uint)System.Runtime.InteropServices.Marshal.SizeOf<TexVertex>(),tv);cl.SetPipeline(texPipe);cl.SetVertexBuffer(0,texVb);cl.SetIndexBuffer(texIb,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,rsSet);cl.DrawIndexed(6,1,0,(int)vs,0);any=true;
        }
        foreach(var child in p.Children)any|=DrawUrbanMaskPart(cl,child,reverseOffset,camX,camY,W,H);return any;
    }
    private void RenderUrbanLifePathMask(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        Vector2 root=o.Pos,a=new(FieldFloat(o,"pointA.x",-100),FieldFloat(o,"pointA.y",0)),b=new(FieldFloat(o,"pointB.x",100),FieldFloat(o,"pointB.y",0));float pathLength=Math.Max(1f,Vector2.Distance(a,b));int sig=HashCode.Combine(root,a,b);
        if(!urbanPathStates.TryGetValue(o,out var st)){st=new UrbanPathRuntime{Rng=unchecked((uint)(sig^0xA17E))};urbanPathStates[o]=st;}if(st.Signature!=sig){st.Signature=sig;st.Walkers.Clear();for(int i=0;i<5;i++)st.Walkers.Add(NewUrbanWalker(ref st.Rng,false,true,pathLength));st.PersonCounter=160;st.VehicleCounter=80;}
        double now=ObjectRuntimeTime(o,atmosphere);if(st.LastTime<0)st.LastTime=now;st.Carry+=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;while(st.Carry>=.025){for(int i=st.Walkers.Count-1;i>=0;i--){var w=st.Walkers[i];w.Progress+=1f/Math.Max(1,w.Duration);if(w.Progress>=1)st.Walkers.RemoveAt(i);}if(st.PersonCounter>0)st.PersonCounter--;if(st.VehicleCounter>0)st.VehicleCounter--;if(st.PersonCounter<=0&&Next01(ref st.Rng)>.98f){st.Walkers.Add(NewUrbanWalker(ref st.Rng,false,false,pathLength));st.PersonCounter=160;}if(st.VehicleCounter<=0&&Next01(ref st.Rng)>.98f){st.Walkers.Add(NewUrbanWalker(ref st.Rng,true,false,pathLength));st.VehicleCounter=80;}st.Carry-=.025;}
        foreach(var w in st.Walkers)
        {
            Vector2 aa=a,bb=b;if(w.Vehicle){Vector2 dd=SafeNorm(bb-aa);aa-=dd*1200;bb+=dd*1200;}Vector2 p=root+Vector2.Lerp(aa,bb,w.Progress);w.Phase=Vector2.Distance(p,root+bb)/(Math.Max(1,w.Step)*2);if(!w.Vehicle)p.Y+=MathF.Abs(MathF.Sin(w.Phase*MathF.PI*2))*5;w.Puppet.Pos=p;UpdateUrbanPart(w.Puppet,w.Phase);float reverseOffset=2*root.X+aa.X+bb.X;
            if(w.Vehicle)
            {
                // UrbanShadowGradient.shader + the same base+8 CreateMesh offsets as PuppetPart.
                const float rs=.22f;Vector2 vp=w.Reverse?new Vector2(-p.X+reverseOffset,p.Y):p;vp=new Vector2(camX+(vp.X-camX)*rs,camY+(vp.Y-camY)*rs);float sx=w.Puppet.Scale.X*16*rs,sy=w.Puppet.Scale.Y*16*rs,propertyAlpha=.25f*(1-w.Depth*.75f),spread=1+w.Depth*6;Vector2[] mo={Vector2.Zero,new(.1f,0),new(-.1f,0),new(0,.1f),new(0,-.1f),new(-.077f,-.077f),new(-.077f,.077f),new(.077f,-.077f),new(.077f,.077f)};
                foreach(var m in mo){Vector2 off=m*spread*16*rs;if(w.Reverse)off.X=-off.X;DrawPass3Quad(cl,vp+off,sx,sy,0,new Vector4(1,1,1,propertyAlpha),16,extraWhiteView,0,Vector4.Zero,camX,camY,W,H,true);}
            }
            else DrawUrbanMaskPart(cl,w.Puppet,reverseOffset,camX,camY,W,H);
        }
        RuntimeObjectLog.WriteOnceInterpolated("RENDER-MASK","UrbanLifePath",o.DataClass,o.Representation,$"0.3.98 UrbanLifePath/UrbanShadow source port: current gizmo root, exact five initial walkers + counters/duration/step, required PuppetPart hierarchy, optional decorations, MaskSource unit quad, magicScale=16 and base+8 meshOffsets per sprite; active={st.Walkers.Count}");
    }

    private void RenderUrbanLifeMaskPrepass(CommandList cl,IntegratedDevToolsState state,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        currentUrbanMaskView=null;if(state?.Objects==null)return;var paths=IntegratedDevToolsRuntime.GetObjects("UrbanLifePath");bool any=false;for(int i=0;i<paths.Count;i++)if(PreviewObjectVisible(paths[i])){any=true;break;}if(!any)return;var target=EnsureUrbanMaskTarget(W,H);cl.SetFramebuffer(target.Framebuffer);cl.ClearColorTarget(0,new RgbaFloat(0,0,0,0));for(int i=0;i<paths.Count;i++){var o=paths[i];if(PreviewObjectVisible(o))RenderUrbanLifePathMask(cl,o,camX,camY,W,H,atmosphere);}currentUrbanMaskView=target.View;
    }

    private readonly struct CandleData
    {
        public readonly Vector2 Pos;public readonly float Depth,Height,Width,Rotation;public readonly Vector4 Variation;public readonly bool HasVariation;
        public CandleData(Vector2 p,float d,float h,float w,float r,Vector4 variation=default,bool hasVariation=false){Pos=p;Depth=d;Height=h;Width=w;Rotation=r;Variation=variation;HasVariation=hasVariation;}
    }
    private readonly struct DynamicCandlePart
    {
        public readonly int Kind; // 0 candle, 1 bowl, 2 pole
        public readonly Vector2 Pos;public readonly float Width,Height,Rotation;public readonly Vector4 Props;
        public DynamicCandlePart(int kind,Vector2 pos,float width,float height,float rotation,Vector4 props){Kind=kind;Pos=pos;Width=width;Height=height;Rotation=rotation;Props=props;}
    }
    private sealed class ParsedUrbanCandles
    {
        public string Raw=string.Empty;public readonly List<CandleData> Candles=new();
    }
    private readonly Dictionary<IntegratedDevToolsState.ObjectInstance,ParsedUrbanCandles> parsedUrbanCandles=new();
    private List<CandleData> ParseUrbanCandles(IntegratedDevToolsState.ObjectInstance o)
    {
        if(o==null)return new List<CandleData>();string raw=o.RawData??string.Empty;
        if(!parsedUrbanCandles.TryGetValue(o,out var cache)){cache=new ParsedUrbanCandles();parsedUrbanCandles[o]=cache;}
        if(string.Equals(cache.Raw,raw,StringComparison.Ordinal))return cache.Candles;
        cache.Raw=raw;cache.Candles.Clear();var t=raw.Split('~');if(t.Length<7||!int.TryParse(t[6],NumberStyles.Any,CultureInfo.InvariantCulture,out int count))return cache.Candles;count=Math.Min(count,(t.Length-7)/6);for(int i=0;i<count;i++){int k=7+i*6;float F(int q,float d=0)=>float.TryParse(t[k+q],NumberStyles.Any,CultureInfo.InvariantCulture,out var v)?v:d;cache.Candles.Add(new CandleData(new Vector2(F(0),F(1)),F(2),F(3,1),F(4,.4f),F(5)));}return cache.Candles;
    }
    private static float CandleVariation(Vector2 p,int salt)=>Hash01((int)MathF.Round(p.X*7f)+salt,(int)MathF.Round(p.Y*11f)-salt);
    private static Vector4 CandleVariation4(CandleData c)=>c.HasVariation?c.Variation:new Vector4(CandleVariation(c.Pos,17),CandleVariation(c.Pos,43),CandleVariation(c.Pos,71),CandleVariation(c.Pos,101));
    private static float CandleHeightAtTime(float initial,float variation,double runtimeTime)
    {
        float h=Math.Max(0,initial),a=(.01f+variation*.01f)*.01f;double ticks=Math.Max(0,runtimeTime)*40.0;
        if(h>1f){double toOne=(h-1f)/Math.Max(1e-8,a);if(ticks<=toOne)return Math.Max(0,h-(float)(a*ticks));ticks-=toOne;h=1f;}
        float shifted=h+1f/9f;return Math.Max(0,(float)(shifted*Math.Exp(-.9f*a*ticks)-1f/9f));
    }

    private void CollectCandleDynamic(CandleData c,RuntimeAtmosphereLayer atmosphere,List<DynamicCandlePart> parts)
    {
        Vector4 variation=CandleVariation4(c);float depth=Math.Clamp(c.Depth,0,1),y=Math.Max(.0001f,CandleHeightAtTime(c.Height,variation.X,atmosphere?.RuntimeTime??0));float num1=1f-(1f-depth)*.1f;
        parts.Add(new DynamicCandlePart(0,c.Pos,c.Width*num1*16f,y*num1*16f,c.Rotation,new Vector4(depth,variation.X,variation.Y,c.Width/y)));
    }

    private void BuildUrbanCandleHolder(IntegratedDevToolsState.ObjectInstance o,RuntimeAtmosphereLayer atmosphere,List<DynamicCandlePart> parts,List<CandleData> candles)
    {
        float height=Math.Max(.05f,FieldFloat(o,"height",1)),scale=Math.Max(.05f,FieldFloat(o,"scale",1)),tilt=FieldFloat(o,"tilt",.3f),depth=Math.Clamp(FieldFloat(o,"depth",.5f),0,1),candleWidth=Math.Max(.05f,FieldFloat(o,"candleWidth",1));
        int seed=(int)FieldFloat(o,"seed",1);uint rng=unchecked((uint)(seed==0?1:seed));int length=Math.Clamp((int)MathF.Floor(Rand(ref rng,1f,4f)),1,3);Vector2 root=o.Pos;
        // The holder is a procedural DynamicLevel object, not a sprite approximation. Keep every
        // bowl/pole/candle in the exact constructor/update topology from UrbanCandleHolder.cs.
        float GetTilt(float q)=>Lerp(tilt,Math.Max(tilt-.1f*height,0),q);
        // Main CandlePole constructor consumes one variation random; Update then sets tilt=GetTilt(1).
        float mainVar=Next01(ref rng),mainTilt=GetTilt(1f),mainH=length*4.5f*height;
        parts.Add(new DynamicCandlePart(2,root,16f,mainH*16f,0,new Vector4(depth,mainVar,mainTilt,1f/mainH)));

        void Bowl(Vector2 bowlPos,float bowlTilt,float bowlScale,float bowlDepth,int minCandles,int maxCandles,bool spawnPoles)
        {
            float bowlVar=Next01(ref rng);int count=Math.Clamp((int)MathF.Floor(Rand(ref rng,minCandles,maxCandles)),minCandles,maxCandles-1);float initialOffset=MathF.Floor(Rand(ref rng,0f,360f));
            parts.Add(new DynamicCandlePart(1,bowlPos,bowlScale*16f,bowlScale*16f,0,new Vector4(bowlDepth,bowlTilt,bowlVar,1)));
            for(int slot=0;slot<count;slot++)
            {
                _=(int)MathF.Floor(Rand(ref rng,-20f,20f));float maxOffset=360f/count,individualOffset=Rand(ref rng,-maxOffset,maxOffset)*.5f;float deg=initialOffset+slot*(360f/count)+individualOffset;Vector2 rv=RotateDeg(Vector2.UnitY,deg);
                float depthOffset=(-rv.Y*.5f+.5f)*.0666f-.0333f,rotation=rv.X*30f;Vector2 slotPos=new Vector2(rv.X,rv.Y*bowlTilt)*(bowlScale*.75f*8f),cp=bowlPos+slotPos;float ch=Rand(ref rng,.5f,1f+bowlScale*.5f);
                Vector4 cv=new(Next01(ref rng),Next01(ref rng),Next01(ref rng),Next01(ref rng));var candle=new CandleData(cp,bowlDepth+depthOffset,ch,.6f*candleWidth,rotation,cv,true);candles.Add(candle);CollectCandleDynamic(candle,atmosphere,parts);
                if(spawnPoles&&Next01(ref rng)>.5f)
                {
                    float pv=Next01(ref rng),ph=bowlScale*.5f*pv,pw=bowlScale*.1f,pd=bowlDepth+depthOffset;
                    parts.Add(new DynamicCandlePart(2,cp,pw*16f,Math.Max(.001f,ph)*16f,180f,new Vector4(pd,pv,bowlTilt,pw/Math.Max(.001f,ph))));
                }
            }
        }
        for(int index=0;index<length;index++){float bowlOffset=MathF.Floor(Rand(ref rng,50f,80f))*index,num=(index+1f)/length,bowlScale=Lerp(5f,3f,num)*scale;Bowl(root+Vector2.UnitY*(bowlOffset*height),GetTilt(num),bowlScale,depth,5,14,index!=0);}
        // Constructor's unusual call passes scale=data.depth and depth=1; Update changes only depth/tilt/pos, so scale stays the authored depth.
        Bowl(root+Vector2.UnitY*(70f*length*height),GetTilt(1f),Math.Max(.001f,depth),depth,3,6,false);
    }

    private static Vector4 HsvToRgbDeepLight(float h,float s,float v)
    {
        h=h-MathF.Floor(h);s=Math.Clamp(s,0f,1f);v=Math.Clamp(v,0f,1f);
        float c=v*s,x=c*(1f-MathF.Abs((h*6f)%2f-1f)),m=v-c;
        float r,g,b;int sector=(int)MathF.Floor(h*6f)%6;
        switch(sector){case 0:r=c;g=x;b=0;break;case 1:r=x;g=c;b=0;break;case 2:r=0;g=c;b=x;break;case 3:r=0;g=x;b=c;break;case 4:r=x;g=0;b=c;break;default:r=c;g=0;b=x;break;}
        return new Vector4(r+m,g+m,b+m,1f);
    }

    private void DrawCandlePost(CommandList cl,CandleData c,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        double rt=atmosphere?.RuntimeTime??0;Vector4 variation=CandleVariation4(c);float depth=Math.Clamp(c.Depth,0,1),y=Math.Max(.0001f,CandleHeightAtTime(c.Height,variation.X,rt)),flameIntensity=Math.Clamp(y,0,1),num1=1f-(1f-depth)*.1f;float agitation=1f;
        float time=(float)rt*.02f*(.1f+agitation*.9f)*40f;Vector2 wobble=new((FlamePerlin(time+variation.X*11f)*2f-1f)*.1f,(FlamePerlin(time+variation.Y*11f)*2f-1f)*.1f);wobble*=.1f+agitation*.9f;
        Vector2 d=RotateDeg(Vector2.UnitY,c.Rotation),basep=ApplyUrbanCandleDepth(c.Pos,depth,camX,camY),flameWorld=c.Pos+d*y*16f,fp=ApplyUrbanCandleDepth(flameWorld,depth,camX,camY);
        float rain=(float)(atmosphere?.RuntimeTime??0);
        // Water container: Futile_White + UrbanCandleSSS, anchorY=0. The body itself is DynamicLevel and is rendered before LevelColor.
        DrawPass3Quad(cl,basep,c.Width*num1*16f,y*num1*16f,c.Rotation,new Vector4(depth,variation.X,variation.Y,c.Width/y),12,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,.5f,0f);
        float num2=1f-(1f-flameIntensity)*(1f-flameIntensity),num3=Math.Clamp(c.Width*2f,.5f,1f);
        if(flameIntensity>.1f)
        {
            float fw=.75f*num1*num2*num3*16f,fh=1.75f*num1*num2*num3*16f;
            DrawPass3Quad(cl,fp,fw,fh,wobble.X*10f,new Vector4(depth,variation.Z,variation.W,agitation),9,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,.5f,.1f);
            Vector2 lp=fp+Vector2.UnitY*(1.75f*num1*num2*num3*8f)+wobble*15f;float deepValue=Math.Clamp(num2*.56f+wobble.Y,0f,1f);Vector4 deepRgb=HsvToRgbDeepLight(.05f,.5f,deepValue);RenderExplicitLight(cl,lp,(5f+7f*num2)*num3*8f,deepRgb,deepValue,camX,camY,W,H,false);
        }
    }
    private void RenderUrbanCandlesForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        var candles=ParseUrbanCandles(o);foreach(var c in candles)DrawCandlePost(cl,c,camX,camY,W,H,atmosphere);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","UrbanCandles",o.DataClass,o.Representation,$"0.3.98 FORCED-LIVE Assembly+ShaderLab: authored candle body is DynamicLevelUrbanCandle pre-LevelColor; post layer uses exact UrbanCandleSSS + UrbanCandleFlame property contract and DeepLightSource; count={candles.Count}");
    }
    private void RenderUrbanCandleHolderForced(CommandList cl,IntegratedDevToolsState.ObjectInstance o,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere)
    {
        var parts=new List<DynamicCandlePart>();var candles=new List<CandleData>();BuildUrbanCandleHolder(o,atmosphere,parts,candles);foreach(var c in candles)DrawCandlePost(cl,c,camX,camY,W,H,atmosphere);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","UrbanCandleHolder",o.DataClass,o.Representation,$"0.3.100 FORCED-LIVE Assembly+ShaderLab: DynamicLevelPole/DynamicLevelBowl are rendered in encoded pre-LevelColor pass; candle bodies use DynamicLevelUrbanCandle; post layer only SSS/flame/deep light. generatedCandles={candles.Count}");
    }

    private static bool TerrainSolid(LevelDocument doc,int x,int wy){int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,x,wy);return t==1||t>=7;}
    private static int TerrainType(LevelDocument doc,int x,int wy)=>RainWorldRoomSpace.RuntimeTerrainAt(doc,x,wy);
    private static bool KarmaCanSpawn(LevelDocument doc,int x,int y){int t=TerrainType(doc,x,y);if(t==2||t==3)return true;return !TerrainSolid(doc,x,y)&&TerrainSolid(doc,x,y-1);}
    private static Vector2 KarmaFloor(LevelDocument doc,int x,int y,float t){float px=t*20;Vector2 p=new(x*20,y*20);int terrain=TerrainType(doc,x,y);if(terrain!=2&&terrain!=3)return p+new Vector2(px,0);return terrain==2?p+new Vector2(px,px):p+new Vector2(px,20f-px);}
    private void InitKarmaPatch(KarmaPatchRuntime st,LevelDocument doc,List<IntegratedDevToolsState.ObjectInstance> patches)
    {
        st.Flowers.Clear();st.Lights.Clear();if(patches.Count==0)return;
        int left=int.MaxValue,right=int.MinValue,bottom=int.MaxValue,top=int.MinValue,seed=0;
        foreach(var o in patches)
        {
            float rad=Math.Max(1,o.Handle.Length());
            left=Math.Min(left,(int)MathF.Floor((o.Pos.X-rad)/20));right=Math.Max(right,(int)MathF.Floor((o.Pos.X+rad)/20));
            bottom=Math.Min(bottom,(int)MathF.Floor((o.Pos.Y-rad)/20));top=Math.Max(top,(int)MathF.Floor((o.Pos.Y+rad)/20));
            seed^=(int)o.Pos.X+doc.Width*20*(int)o.Pos.Y;
        }
        st.Rng=unchecked((uint)seed);if(st.Rng==0)st.Rng=1;int lightCooldown=0;
        for(int y=bottom;y<=top;y++)for(int x=left;x<=right;x++)if(KarmaCanSpawn(doc,x,y))
        {
            Vector2 mid=KarmaFloor(doc,x,y,.5f);float amount=0,sum=0,glowS=0,glowR=0;Vector2 direction=Vector2.Zero;
            foreach(var o in patches)
            {
                float rad=Math.Max(1,o.Handle.Length()),f=InverseLerp(rad,0,Vector2.Distance(mid,o.Pos));
                amount+=f*(1-amount);sum+=f;direction+=f*(SafeNorm(o.Handle)*FieldFloat(o,"tilt",.5f));glowS+=f*FieldFloat(o,"glowStrength",.25f);glowR+=f*FieldFloat(o,"glowRadius",.5f);
            }
            if(sum<=.0001f)continue;direction/=sum;glowS/=sum;glowR/=sum;bool spawned=false;
            for(int q=0;q<3;q++)if(Next01(ref st.Rng)<amount)
            {
                spawned=true;float t=Lerp(amount,MathF.Pow(Next01(ref st.Rng),2),Next01(ref st.Rng));
                Vector2 root=KarmaFloor(doc,x,y,Next01(ref st.Rng));
                float variation=Math.Clamp(.75f+Rand(ref st.Rng,-.25f,.25f),.5f,1f);
                Vector2 ideal=root+RotateDeg(new Vector2(0,30*t*variation),Rand(ref st.Rng,-10,10));
                st.Flowers.Add(new KarmaFlowerRuntime{Root=root,Pos=ideal,LastPos=ideal,Ideal=ideal,Direction=RotateDeg(direction,Rand(ref st.Rng,-25,25)),Radius=Lerp(4,8,t),Depth=Next01(ref st.Rng),GlowStrength=glowS,GlowRadius=glowR,Influence=amount});
            }
            if(lightCooldown==0&&spawned&&glowS>0&&glowR>0){st.Lights.Add(new KarmaLightRuntime{Pos=mid+new Vector2(0,15),Alpha=.4f*glowS,Rad=Lerp(80f,150f,amount)*glowR*2f});lightCooldown=1;}else if(lightCooldown>0)lightCooldown--;
        }
        st.Flowers.Sort((a,b)=>a.Depth.CompareTo(b.Depth));
    }
    private void RenderKarmaFlowerPatchForced(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance owner,float camX,float camY,int W,int H,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        var patchObjects=IntegratedDevToolsRuntime.GetObjects("KarmaFlowerPatch");IntegratedDevToolsState.ObjectInstance firstPatch=null;for(int i=0;i<patchObjects.Count;i++)if(PreviewObjectVisible(patchObjects[i])){firstPatch=patchObjects[i];break;}
        if(firstPatch==null||!ReferenceEquals(owner,firstPatch))return;
        var patches=new List<IntegratedDevToolsState.ObjectInstance>();for(int i=0;i<patchObjects.Count;i++)if(PreviewObjectVisible(patchObjects[i]))patches.Add(patchObjects[i]);
        var hc=new HashCode();hc.Add(doc.Width);hc.Add(doc.Height);foreach(var p in patches){hc.Add(p.Pos);hc.Add(p.Handle);hc.Add(FieldFloat(p,"tilt",.5f));hc.Add(FieldFloat(p,"glowStrength",.25f));hc.Add(FieldFloat(p,"glowRadius",.5f));}int sig=hc.ToHashCode();
        if(!karmaStates.TryGetValue(owner,out var st)){st=new KarmaPatchRuntime();karmaStates[owner]=st;}
        if(st.Signature!=sig){st.Signature=sig;InitKarmaPatch(st,doc,patches);}
        double now=ObjectRuntimeTime(owner,atmosphere);if(st.LastTime<0)st.LastTime=now;st.Carry+=Math.Clamp(now-st.LastTime,0,.25);st.LastTime=now;
        var wind=IntegratedDevToolsRuntime.GetEffect("FlowerWind");float wa=0,wb=0,turb=0;
        if(wind!=null){float[] e=wind.ExtraAmounts??Array.Empty<float>();wa=((wind.Amount*2)-1)*2;wb=(((e.Length>0?e[0]:.5f)*2)-1)*2;turb=(e.Length>1?e[1]:0)*5*((wa+wb)>0?-1:1);}
        while(st.Carry>=.025)
        {
            st.WindScroll+=turb/40f;foreach(var f in st.Flowers){f.LastPos=f.Pos;f.Pos+=f.Vel;f.Vel*=.8f;float pn=FlowerPerlin(f.Root.X/100f+st.WindScroll,st.WindScroll/10f);f.Vel.X+=Lerp(wa,wb,pn);f.Vel+=(f.Ideal-f.Pos)*.1f;float d=Vector2.Distance(f.Pos,f.Root),ideal=Vector2.Distance(f.Ideal,f.Root);if(d>ideal){Vector2 corr=(d-ideal)*SafeNorm(f.Root-f.Pos);f.Pos+=corr;f.Vel+=corr;}}st.Carry-=.025;
        }
        float ts=(float)Math.Clamp(st.Carry/.025,0,1);Vector4 stalk=Lerp(PalettePixel(paletteBytes,2,7),PalettePixel(paletteBytes,1,7),.3f);
        Vector4 gold=new(.529f,.365f,.184f,1),antiGold=Hsl(.5861111f,.6f,.2f);int fi=0;
        foreach(var f in st.Flowers)
        {
            Vector2 fpWorld=Vector2.Lerp(f.LastPos,f.Pos,ts),vec=fpWorld-f.Root,ps2World=fpWorld+SafeNorm(vec)*(f.Radius*.75f);
            Vector2 root=ApplyDepthExact(f.Root,f.Depth,camX,camY),fp=ApplyDepthExact(fpWorld,f.Depth,camX,camY),ps2=ApplyDepthExact(ps2World,f.Depth,camX,camY);
            var vv=new List<ColorVertex>();var ii=new List<ushort>();AddRibbon(vv,ii,root,fp,.75f,.75f,stalk,camX,camY,W,H);DrawShapes(cl,vv,ii);
            Vector3 d3=new(f.Direction.X,f.Direction.Y,MathF.Sqrt(Math.Max(0,1-f.Direction.LengthSquared())));Vector2 norm=SafeNorm(new Vector2(-d3.Y,d3.X)),up=SafeNorm(new Vector2(d3.Z*norm.Y,-d3.Z*norm.X));
            for(int k=0;k<4;k++)
            {
                float ang=k*MathF.PI/2+fi;Vector2 p2World=ps2World+(up*MathF.Sin(ang)+norm*MathF.Cos(ang))*f.Radius,p2=ApplyDepthExact(p2World,f.Depth,camX,camY);
                DrawFutileSprite(cl,"KarmaPetal",fp,.375f,Math.Max(.1f,Vector2.Distance(fp,p2)/20f),RwVecToDeg(p2-fp),gold,.5f,0,camX,camY,W,H);
            }
            DrawFutileSprite(cl,"FoodCircleA",ps2,f.Radius*2/20f,f.Radius*Math.Max(.2f,up.Length())*2/20f,RwVecToDeg(up),gold,.5f,.5f,camX,camY,W,H);
            // Exact DrawSprites effect sprites: Futile_White scale 75/16 + FlatLightBehindTerrain (AntiGold,.4),
            // scale 40/16 + FlatLightBehindTerrain (Gold,.5), and scale 40/16 + GoldenGlow (alpha .8).
            // These are shader sprites, not LightSource circles; using the supplied ShaderLab removes the blue halo.
            float rain=(float)(atmosphere?.ShaderRainTime??0);
            DrawPass3Quad(cl,ps2,75f,75f,0,new Vector4(antiGold.X,antiGold.Y,antiGold.Z,.4f),7,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,grabOverride:neutralGrabView);
            DrawPass3Quad(cl,ps2,40f,40f,0,new Vector4(gold.X,gold.Y,gold.Z,.5f),7,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false,grabOverride:neutralGrabView);
            DrawPass3Quad(cl,ps2,40f,40f,0,new Vector4(gold.X,gold.Y,gold.Z,.8f),8,extraWhiteView,rain,Vector4.Zero,camX,camY,W,H,false);
            fi++;
        }
        // glowStrength/glowRadius create independent LightSources during PlaceFlowers, not per-flower effect sprites.
        Vector4 satGold=new(Math.Min(1,gold.X*2f),Math.Min(1,gold.Y*2f),Math.Min(1,gold.Z*2f),1);
        Vector4 roomLight=Lerp(satGold,new Vector4(1,1,1,1),.5f);foreach(var l in st.Lights)RenderExplicitLight(cl,l.Pos,l.Rad,roomLight,l.Alpha,camX,camY,W,H,false);
        RuntimeObjectLog.WriteOnceInterpolated("RENDER","KarmaFlowerPatch",owner.DataClass,owner.Representation,$"0.3.319 FORCED-LIVE ROOM-GLOBAL aggregation of {patches.Count} patch(es), combined influence amount += f*(1-amount), weighted Direction/glow, terrain floor/slope placement, 3 attempts/tile, depth sort, FlowerWind 40Hz minimum/maximum/turbulence equations, KarmaPetal x4 + FoodCircleA + glow; flowers={st.Flowers.Count}, roomLights={st.Lights.Count}. FlowerWind source calls Unity-native Mathf.PerlinNoise, unavailable in Assembly/ShaderLab, so preview noise is deterministic coherent but not claimed bit-identical. PhysicalObject pushes remain gameplay-only; supplied FlatLightBehindTerrain + GoldenGlow ShaderLab used");
    }

}
