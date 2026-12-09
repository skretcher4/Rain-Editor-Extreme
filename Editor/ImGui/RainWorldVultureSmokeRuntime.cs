using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed class RainWorldVultureSmokeParticleRuntime
{
    public Vector2 Pos,LastPos,Vel,DriftDir;
    public float Life=1f,LastLife=1f,LifeTime=40f,Power;
    public int Age;
    public bool ConnectedToPrevious;
}

internal sealed class RainWorldVultureSmokeEmitterRuntime
{
    public Vector2 Pos;
    public int Counter=99;
    public readonly List<RainWorldVultureSmokeParticleRuntime> Particles=new();
}

internal sealed partial class RainWorldCreatureRuntime
{
    private void EmitVultureSmoke(RainWorldVultureSmokeEmitterRuntime smoke,Vector2 pos,Vector2 vel,float power)
    {
        // NewVultureSmoke.EmitSmoke(): AddParticle(pos, vel*power,
        // LerpMap(power,.3,0,Lerp(20,60,Random.value),Lerp(60,100,Random.value))).
        float a=20f+(float)rng.NextDouble()*40f,b=60f+(float)rng.NextDouble()*40f;
        float t=Math.Clamp((power-.3f)/(0f-.3f),0f,1f);
        var p=new RainWorldVultureSmokeParticleRuntime
        {
            Pos=pos,LastPos=pos,Vel=vel*power,LifeTime=a+(b-a)*t,Power=power,
            ConnectedToPrevious=smoke.Counter<2&&smoke.Particles.Count>1
        };
        float ang=(float)rng.NextDouble()*MathF.PI*2f;p.DriftDir=new Vector2(MathF.Cos(ang),MathF.Sin(ang));
        smoke.Particles.Add(p);smoke.Counter=0;
    }

    private void UpdateVultureSmoke(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var s=c.Vulture;if(s==null)return;
        IEnumerable<RainWorldVultureSmokeEmitterRuntime> emitters=s.Smoke;
        if(s.IsKing&&s.KingTusks!=null)emitters=emitters.Concat(new[]{s.KingTusks.Smoke});
        foreach(var smoke in emitters)
        {
            for(int i=smoke.Particles.Count-1;i>=0;i--)
            {
                var p=smoke.Particles[i];p.LastLife=p.Life;p.LastPos=p.Pos;p.Pos+=p.Vel;p.Life=Math.Max(0f,p.Life-1f/Math.Max(1f,p.LifeTime));p.Age++;
                // NewVultureSmokeSegment.Update() + WindAndDrag().
                float drift=MathF.Sin(Math.Clamp((p.Life-.55f)/(.75f-.55f),0f,1f)*MathF.PI)*.6f*p.Power;p.Vel+=p.DriftDir*drift;
                float mag=p.Vel.Length();if(mag>0f)p.Vel*=.5f+.5f/MathF.Pow(mag,.5f);
                p.Vel+=VultureSmokePerlinWind(p.Pos)*2f;
                int prox=TerrainProximity(WorldToTile(p.Pos,doc),doc,8);
                if(prox<3)
                {
                    Vector2 away=Vector2.Zero;ReadOnlySpan<Vector2> dirs=stackalloc Vector2[]{new(-20,0),new(20,0),new(0,-20),new(0,20),new(-14,-14),new(14,-14),new(-14,14),new(14,14)};
                    foreach(var d in dirs)if(TerrainProximity(WorldToTile(p.Pos+d,doc),doc,8)>prox)away+=SafeNormalize(d);
                    if(away.LengthSquared()>.001f)p.Vel+=SafeNormalize(away)*.035f;
                }
                if(IsSolid(p.Pos,doc,false)&&!IsSolid(p.LastPos,doc,false)){p.Pos=p.LastPos;p.Vel*=-.4f;p.Life=Math.Max(0f,p.Life-.02f);}
                if(p.Life<=0f&&p.LastLife<=0f)smoke.Particles.RemoveAt(i);
            }

            // MeshSmoke segment push-apart and NewVultureSmoke.PushPow pair velocity equalization.
            for(int i=0;i<smoke.Particles.Count;i++)
            {
                var a=smoke.Particles[i];float conA=VultureSmokeConDist(a);
                for(int j=Math.Max(0,i-5);j<i;j++)
                {
                    var b=smoke.Particles[j];float d=Vector2.Distance(a.Pos,b.Pos),con=Math.Max(conA,VultureSmokeConDist(b));
                    if(d<con&&d>.001f){Vector2 corr=VDir(a.Pos,b.Pos)*(d-con)*.25f;a.Pos+=corr;a.Vel+=corr;b.Pos-=corr;b.Vel-=corr;}
                }
                float pa=VultureSmokePushPow(a);if(pa<=0f)continue;
                for(int j=i-1;j>=0;j--)
                {
                    var b=smoke.Particles[j];float d=Vector2.Distance(a.Pos,b.Pos);if(d>=60f)continue;float pb=VultureSmokePushPow(b),den=pa+pb;if(den<=.0001f)continue;
                    Vector2 avg=(a.Vel+b.Vel)*.5f;float m=Math.Clamp((60f-d)/30f,0f,1f);a.Vel=Vector2.Lerp(a.Vel,avg,pb/den*m);b.Vel=Vector2.Lerp(b.Vel,avg,pa/den*m);
                }
            }

            // VultureThruster.Update(): wing smoke WindDrag/WindPuff.
            for(int w=0;w<2;w++)if(s.Wings[w].Mode==RainWorldVultureWingMode.Fly)
            {
                var wing=s.Wings[w];Vector2 tip=wing.Pos[^1];Vector2 wind=VDir(c.Chunks[2+w].Pos,tip)*(2f*MathF.Sin(MathF.PI*2f*s.WingFlap))+wing.Vel[^1]*.4f;
                VultureSmokeWindDrag(smoke,tip,wind,120f);
                if(s.WingFlap>.2f&&s.WingFlap<.4f)VultureSmokeWindPuff(smoke,tip,4f,240f);
            }
        }
    }

    private static float VultureSmokePushPow(RainWorldVultureSmokeParticleRuntime p)=>Math.Clamp((p.Life-.65f)/(.85f-.65f),0f,1f)*p.Power;
    private static float VultureSmokeConDist(RainWorldVultureSmokeParticleRuntime p)=>VultureSmokeLerpMap(p.Life,1f,.7f,4f,20f,3f)*p.Power;
    internal static float VultureSmokeRadius(RainWorldVultureSmokeParticleRuntime p)
    {
        float r=VultureSmokeLerpMap(p.Life,1f,.7f,4f,20f,3f)+MathF.Sin(Math.Clamp((.7f-p.Life)/.7f,0f,1f)*MathF.PI)*8f;
        r=Math.Min(r,5f+25f*p.Power);return r*(2f-VultureSmokeOpacity(p));
    }
    internal static float VultureSmokeOpacity(RainWorldVultureSmokeParticleRuntime p)
    {
        float nextDist=20f+Math.Min(230f,p.Vel.Length()*6f);float distFade=VultureSmokeLerpMap(nextDist,20f,250f,1f,0f,1.5f);
        float late=Math.Clamp((1f-p.Life)/.1f,0f,1f);float pow=.5f+.5f*Math.Clamp((p.Power-.2f)/.2f,0f,1f);
        return Math.Clamp((p.Life/.7f),0f,1f)*((1f-late)*distFade+late)*pow;
    }
    private static float VultureSmokeLerpMap(float v,float a,float b,float x,float y,float exp=1f){float t=Math.Clamp((v-a)/(b-a),0f,1f);t=MathF.Pow(t,exp);return x+(y-x)*t;}

    private static void VultureSmokeWindDrag(RainWorldVultureSmokeEmitterRuntime smoke,Vector2 pos,Vector2 vel,float size)
    {
        float vm=vel.Length();if(vm<.0001f)return;Vector2 vn=vel/vm;
        foreach(var p in smoke.Particles)
        {
            Vector2 delta=p.Pos-pos;float dm=delta.Length();if(dm<.0001f)continue;float f=Vector2.Dot(vn,delta/dm);float reach=size+vm*(5f-f*2f);float num=Math.Clamp((reach-dm)/Math.Max(.001f,reach-size),0f,1f);
            if(f<0f){pos-=vel*(MathF.Abs(f)*2f);num*=1f+(0.5f-1f)*MathF.Abs(f);}p.Vel+=VDir(p.Pos,pos)*(num*vm*-f*.8f);
        }
    }
    private static void VultureSmokeWindPuff(RainWorldVultureSmokeEmitterRuntime smoke,Vector2 pos,float frc,float rad)
    {
        foreach(var p in smoke.Particles){float d=Vector2.Distance(pos,p.Pos);if(d>=rad)continue;float n=MathF.Pow(Math.Clamp((rad-d)/rad,0f,1f),.2f);p.Vel+=VDir(pos,p.Pos)*(frc*n);}
    }

    private static Vector2 VultureSmokePerlinWind(Vector2 p)
    {
        // Same frequencies/amplitude as SmokeSystem.PerlinWind; deterministic smooth value noise substitutes Unity Mathf.PerlinNoise.
        float n1=VultureSmokeNoise(23413f+p.X/41.5f,521f-p.Y/41.5f),n2=VultureSmokeNoise(2341.235f-p.X/41.5f,88712.11f+p.Y/41.5f);
        return new Vector2(.17f*n1-.075f,.17f*n2-.075f);
    }
    private static float VultureSmokeNoise(float x,float y)
    {
        int x0=(int)MathF.Floor(x),y0=(int)MathF.Floor(y);float tx=x-x0,ty=y-y0,sx=tx*tx*(3f-2f*tx),sy=ty*ty*(3f-2f*ty);
        float H(int xx,int yy){uint h=(uint)(xx*374761393+yy*668265263);h=(h^(h>>13))*1274126177u;return (h&0xFFFFFF)/16777215f;}
        float a=H(x0,y0)+(H(x0+1,y0)-H(x0,y0))*sx,b=H(x0,y0+1)+(H(x0+1,y0+1)-H(x0,y0+1))*sx;return a+(b-a)*sy;
    }
}
