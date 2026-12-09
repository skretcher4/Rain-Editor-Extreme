using System;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    private static Vector4 VultureSmokeColor(float x)
    {
        // NewVultureSmokeSegment.VultureSmokeColor(): HSL(0,.5,.8) -> HSL(.9,.5,.15), then 30% toward direct RGB lerp.
        float t=Math.Clamp(x,0f,1f);
        Vector4 a=VultureHsl(0f,.5f,.8f),b=VultureHsl(.9f,.5f,.15f);
        Vector4 hslLerp=VultureHsl(.9f*t,.5f,.8f+(.15f-.8f)*t);
        Vector4 rgbLerp=Vector4.Lerp(a,b,t);
        return Vector4.Lerp(hslLerp,rgbLerp,.3f);
    }

    private static uint VultureSmokeTint(Vector4 c,float alpha){c.W=Math.Clamp(alpha,0f,1f);return VultureColor(c);}

    private static void DrawVanillaVultureSmoke(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c.Vulture;if(s==null)return;
        var emitters=new System.Collections.Generic.List<RainWorldVultureSmokeEmitterRuntime>(s.Smoke);if(s.IsKing&&s.KingTusks!=null)emitters.Add(s.KingTusks.Smoke);
        foreach(var emitter in emitters)
        {
            var ps=emitter.Particles;
            for(int i=0;i<ps.Count;i++)
            {
                var p=ps[i];float op=RainWorldCreatureRuntime.VultureSmokeOpacity(p);if(op<=.005f)continue;
                float rad=RainWorldCreatureRuntime.VultureSmokeRadius(p);float colorT=Math.Clamp((p.Age-1f)/(4f+15f*p.Power),0f,1f);Vector4 col=VultureSmokeColor(colorT);
                Vector2 sp=DevWorldToScreen(p.Pos,canvasMin);float sr=Math.Max(1f,rad/20f*Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale));
                // Hybrid FireSmoke sprites: two soft lobes at the current and next positions.
                dl.AddCircleFilled(sp,sr*1.05f,VultureSmokeTint(col,MathF.Pow(op,.6f)*(.5f+.5f*Math.Clamp((p.Power-.2f)/.2f,0f,1f))),18);
                if(i>0&&p.ConnectedToPrevious)
                {
                    var q=ps[i-1];float qr=RainWorldCreatureRuntime.VultureSmokeRadius(q),qop=RainWorldCreatureRuntime.VultureSmokeOpacity(q);Vector2 qp=DevWorldToScreen(q.Pos,canvasMin);
                    Vector2 d=qp-sp;float len=d.Length();if(len>.001f)
                    {
                        Vector2 n=new(-d.Y/len,d.X/len);float rr1=sr,rr2=Math.Max(1f,qr/20f*Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale));
                        Vector2 a=sp+n*rr1,b=sp-n*rr1,cc=qp-n*rr2,dd=qp+n*rr2;uint trail=VultureSmokeTint(col,Math.Min(op,qop)*.55f);
                        dl.AddTriangleFilled(a,b,cc,trail);dl.AddTriangleFilled(a,cc,dd,trail);
                    }
                }
            }
        }
    }
}
