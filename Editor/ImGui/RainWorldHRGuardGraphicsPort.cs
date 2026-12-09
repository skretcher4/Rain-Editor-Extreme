using System;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    private static Vector4 HRGuardBaseColor(float flash)
    {
        Vector4 gold=new(1.058f,.73f,.368f,1f);float t=Math.Clamp(flash,0f,1f);return new Vector4(TGMix(.01f,gold.X,t),TGMix(.01f,gold.Y,t),TGMix(.01f,gold.Z,t),1f);
    }

    private static uint HRGuardAlpha(Vector4 c,float alpha){c.W=Math.Clamp(alpha,0f,1f);return TGColor(c);}

    private static float HRGuardHaloRad(RainWorldVoidChainHaloState h,float circle,float ts)
        =>(circle+1f)*20f+TGMix(h.Rad[0,1],h.Rad[0,0],ts)*TGMix(h.Rad[1,1],h.Rad[1,0],ts);

    private static void DrawHRGuardRuntime(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c?.HRGuard;if(s==null)return;float ts=Math.Clamp(creatureRuntime.RenderAlpha,0f,1f);
        RuntimeObjectLog.WriteOnce("RENDER","HRGuard",c.SourcePlacedObject?.DataClass??"PlacedObject.ConsumableObjectData",c.SourcePlacedObject?.Representation??"ConsumableRepresentation","MoreSlugcats.HRGuardManager + VoidChain source port: 3-hit TempleGuard manager, RoomExit chains, 128-point constraints, ChainGraphic alpha taper, VoidChain.Halo and ChainFragments");
        foreach(var ch in s.Chains)DrawHRVoidChain(dl,ch,canvasMin,ts);foreach(var f in s.Fragments)DrawHRChainFragment(dl,f,canvasMin,ts);
    }

    private static void DrawHRChainFragment(ImDrawListPtr dl,RainWorldChainFragmentState f,Vector2 canvasMin,float ts)
    {
        Vector2 p=Vector2.Lerp(f.LastPos,f.Pos,ts);float rot=TGMix(f.LastRotation,f.Rotation,ts);Vector2 dir=new(MathF.Cos(rot*MathF.PI/180f),MathF.Sin(rot*MathF.PI/180f));p+=dir*1.5f;float alpha=Math.Clamp(1f-f.DisappearCounter/(f.Lifetime-10f),0f,1f);
        Vector4 gold=new(1.058f,.73f,.368f,alpha);DrawVanillaAtlasSpriteRotated(dl,canvasMin,"ChainFrag",p,dir,.75f,.75f,.5f,.5f,TGColor(gold));
    }

    private static void DrawHRVoidChain(ImDrawListPtr dl,RainWorldVoidChainState ch,Vector2 canvasMin,float ts)
    {
        if(ch?.Pos==null||ch.Pos.Length<2)return;Vector4 baseC=HRGuardBaseColor(ch.ColorFlash);int n=ch.Pos.Length;Vector2 prev=Vector2.Lerp(ch.Last[0],ch.Pos[0],ts);float half=4f;
        // VoidChain.ChainGraphic.DrawSprite: long mesh, 8 world-pixel total width. The original
        // texture is Illustrations/chain.png; the standalone ImGui overlay preserves the exact
        // mesh silhouette/color/alpha taper even when that HeavyTexturesCache atlas is not loaded.
        for(int i=1;i<n;i++)
        {
            Vector2 cur=Vector2.Lerp(ch.Last[i],ch.Pos[i],ts),dir=TGDir(cur,prev),perp=TGPerpG(dir);float t=(i-.5f)/(n-1f);
            // Custom.LerpExpEaseIn(0,1,t) = 2^(10*(t-1)).
            float taper=1f-MathF.Pow(2f,10f*(t-1f)),alpha=Math.Clamp(ch.ProximityAlpha*taper,0f,1f);uint col=HRGuardAlpha(baseC,alpha);
            Vector2 a=prev-perp*half,b=prev+perp*half,c=cur+perp*half,d=cur-perp*half;
            dl.AddQuadFilled(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),DevWorldToScreen(c,canvasMin),DevWorldToScreen(d,canvasMin),col);prev=cur;
        }
        DrawHRVoidHalo(dl,ch,canvasMin,ts,baseC);
    }

    private static Vector2 HRHaloGlyphPos(RainWorldVoidChainHaloState h,int glyph,float ts)
    {
        if(h.Glyphs==null||h.Glyphs.Length==0)return Vector2.Zero;float gp=TGMix(h.GlyphPositions[glyph,1],h.GlyphPositions[glyph,0],ts);if(-gp<0f)return Vector2.Zero;
        float rot=TGMix(h.Rotation[0,1],h.Rotation[0,0],ts),ang=(glyph/(float)h.Glyphs.Length+rot)*MathF.PI*2f;float rad=HRGuardHaloRad(h,-gp,ts);return new Vector2(MathF.Cos(ang),MathF.Sin(ang))*rad;
    }

    private static void DrawHRVoidHalo(ImDrawListPtr dl,RainWorldVoidChainState ch,Vector2 canvasMin,float ts,Vector4 baseC)
    {
        var h=ch.Halo;if(h==null)return;Vector2 center=Vector2.Lerp(h.LastPos,h.Pos,ts);float worldToScreen=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale/20f);
        for(int i=0;i<3;i++)
        {
            if(i>=h.RingsActive*2)continue;float rad=HRGuardHaloRad(h,i-.5f,ts),alpha=rad<=.0001f?0f:1f/rad;dl.AddCircle(DevWorldToScreen(center,canvasMin),Math.Max(.5f,rad*worldToScreen),HRGuardAlpha(baseC,alpha),64,Math.Max(1f,worldToScreen));
        }
        if(h.Glyphs!=null)for(int g=0;g<h.Glyphs.Length;g++)
        {
            if(h.Glyphs[g]<0)continue;Vector2 gp=center+HRHaloGlyphPos(h,g,ts);float hide=TGMix(h.GlyphPositions[g,1],h.GlyphPositions[g,0],ts);Vector2 radial=TGDir(center,gp);if(radial.LengthSquared()<.0001f)radial=Vector2.UnitY;
            string atlas="haloGlyph"+h.Glyphs[g];uint col=HRGuardAlpha(baseC,hide>=.999f?0f:1f);DrawVanillaAtlasSpriteRotated(dl,canvasMin,atlas,gp,radial,1f,1f,.5f,.5f,col);
        }
        for(int i=0;i<10;i++)
        {
            if(h.Lines[i,2]>=h.RingsActive-1)continue;float u=TGMix(h.Lines[i,1],h.Lines[i,0],ts),ang=u*MathF.PI*2f;Vector2 radial=new(MathF.Cos(ang),MathF.Sin(ang));float r=HRGuardHaloRad(h,h.Lines[i,2]*2f+1f,ts),a=HRGuardHaloRad(h,h.Lines[i,2]-.5f,ts),b=HRGuardHaloRad(h,h.Lines[i,2]+.5f,ts);Vector2 p=center+radial*r;
            dl.AddLine(DevWorldToScreen(p-radial*MathF.Abs(a-b)*.5f,canvasMin),DevWorldToScreen(p+radial*MathF.Abs(a-b)*.5f,canvasMin),TGColor(baseC),Math.Max(1f,worldToScreen));
        }
        for(int i=0;i<5;i++)
        {
            if(h.SmallCircles[i,3]>=h.RingsActive*2)continue;float u=TGMix(h.SmallCircles[i,1],h.SmallCircles[i,0],ts),ang=u*MathF.PI*2f;float a=HRGuardHaloRad(h,h.SmallCircles[i,2]-.5f,ts),b=HRGuardHaloRad(h,h.SmallCircles[i,3]-.5f,ts),rad=MathF.Abs(b-a)*.5f;Vector2 p=center+new Vector2(MathF.Cos(ang),MathF.Sin(ang))*TGMix(a,b,.5f);float alpha=Math.Abs(b-a)<.0001f?0f:2f/MathF.Abs(b-a);
            dl.AddCircle(DevWorldToScreen(p,canvasMin),Math.Max(.5f,rad*worldToScreen),HRGuardAlpha(baseC,alpha),32,Math.Max(1f,worldToScreen));
        }
    }
}
