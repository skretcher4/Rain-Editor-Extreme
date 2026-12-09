using System;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    private static uint TGColor(Vector4 x)
    {
        byte r=(byte)Math.Clamp((int)MathF.Round(x.X*255f),0,255),g=(byte)Math.Clamp((int)MathF.Round(x.Y*255f),0,255),b=(byte)Math.Clamp((int)MathF.Round(x.Z*255f),0,255),a=(byte)Math.Clamp((int)MathF.Round(x.W*255f),0,255);
        return (uint)(a<<24|b<<16|g<<8|r);
    }
    private static Vector2 TGDir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.0001f?d/l:Vector2.UnitY;}
    private static Vector2 TGPerpG(Vector2 d)=>new(-d.Y,d.X);
    private static Vector2 TGSlerpG(Vector2 a,Vector2 b,float t)
    {
        a=TGDir(Vector2.Zero,a);b=TGDir(Vector2.Zero,b);t=Math.Clamp(t,0f,1f);float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f);
        if(dot>.9995f)return TGDir(Vector2.Zero,Vector2.Lerp(a,b,t));
        if(dot<-.9995f){Vector2 p=TGPerpG(a);float ang=MathF.PI*t;return TGDir(Vector2.Zero,a*MathF.Cos(ang)+p*MathF.Sin(ang));}
        float th=MathF.Acos(dot),sn=MathF.Sin(th);return TGDir(Vector2.Zero,a*(MathF.Sin((1f-t)*th)/sn)+b*(MathF.Sin(t*th)/sn));
    }
    private static float TGMix(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static Vector2 TGBezier(Vector2 a,Vector2 b,Vector2 c,Vector2 d,float t)
    {float u=1-t;return a*u*u*u+b*3*u*u*t+c*3*u*t*t+d*t*t*t;}
    private static Vector2 TGInverseKinematic(Vector2 a,Vector2 c,float lenA,float lenB,float flip)
    {
        // Exact RWCustom.Custom.InverseKinematic geometry used by TempleGuardGraphics.Arm.DrawSprites.
        float d=Math.Max(.0001f,Vector2.Distance(a,c));
        float cos=Math.Clamp((d*d+lenA*lenA-lenB*lenB)/(2f*d*lenA),.2f,.98f);
        float off=MathF.Acos(cos)*flip;
        float baseAng=MathF.Atan2(c.X-a.X,c.Y-a.Y);
        float ang=baseAng+off;
        return a+new Vector2(MathF.Sin(ang),MathF.Cos(ang))*lenA;
    }

    private static void DrawTempleGuardRuntime(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c?.TempleGuard;if(s==null||c.Chunks.Count<5)return;float ts=Math.Clamp(creatureRuntime.RenderAlpha,0f,1f);
        var src=c.SourcePlacedObject;RuntimeObjectLog.WriteOnce("RENDER","TempleGuard",src?.DataClass??"null",src?.Representation??"PlacedObjectRepresentation","0.3.141 FORCED-LIVE TempleGuardGraphics vanilla CheckFlip + GenericBodyPart terrain sync; 5 BodyChunks/10 connections + TempleGuardGraphics guardHead/guardEye/guardianArm/guardianArmB/haloGlyph assets; standalone exit graph/session adaptation documented in audit");
        TryGetCreatureRuntimePalette(out _,out Vector4 black,out _);uint blackU=TGColor(black);Vector4 gold=new(1.058f,.73f,.368f,1f);uint goldU=TGColor(gold);
        Vector2 head=Vector2.Lerp(c.MainChunk.LastPos,c.MainChunk.Pos,ts);Vector2 stone=TempleGuardRenderStoneDir(c,ts);Vector2 armDir=TempleGuardRenderArmDir(c,s,ts);

        // TempleGuardGraphics robes: exact Dangler.DrawSprite long-mesh geometry (2x10).
        // Vanilla applies TentaclePlant shader to these meshes; RVE uses the same per-robe alpha and topology.
        for(int side=0;side<2;side++)for(int ri=0;ri<10;ri++)
        {
            var r=s.Robes[side,ri];if(r?.Pos==null||r.Pos.Length==0)continue;Vector4 rc=black;rc.W=Math.Clamp(r.Alpha,0,1);uint col=TGColor(rc);
            Vector2 root=head+stone*9.5f,b=root;Vector2[] verts=new Vector2[r.Pos.Length*4];float stretched=r.StretchedRad.Length>0?r.StretchedRad[0]:r.BaseRad;
            for(int k=0;k<r.Pos.Length;k++)
            {
                Vector2 a=Vector2.Lerp(r.Last[k],r.Pos[k],ts),dir=TGDir(b,a),perp=TGPerpG(dir);float overlap=Vector2.Distance(a,b)/5f,curr=k<r.StretchedRad.Length?r.StretchedRad[k]:r.BaseRad;
                Vector2 join=perp*((stretched+curr)*.5f);
                if(k==0){verts[k*4]=b-join;verts[k*4+1]=b+join;}
                else{verts[k*4]=b-join+dir*overlap;verts[k*4+1]=b+join+dir*overlap;}
                verts[k*4+2]=a-perp*curr-dir*overlap;verts[k*4+3]=a+perp*curr-dir*overlap;stretched=curr;b=a;
            }
            DrawVultureLongMeshTriangles(dl,canvasMin,verts,_=>col);
        }

        // Four arms: Bezier upper arm mesh + guardianArm/guardianArmB forearm sprites + bead chains.
        for(int h=0;h<2;h++)for(int side=0;side<2;side++)DrawTempleGuardArm(dl,c,s,s.Arms[h,side],canvasMin,ts,head,stone,armDir,blackU);

        // HeadSprite / EyeSprite exactly use guardHead + guardEye and StoneDir rotation.
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"guardHead",head,stone,1f,1f,.5f,.5f,blackU);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"guardEye",head+new Vector2(1,-1),stone,1f,1f,.5f,.5f,TGColor(Vector4.Lerp(black,Vector4.One,.05f)));
        float eye=Math.Clamp(Math.Max(TGMix(s.LastTelekinesis,s.Telekinesis,ts),Math.Min(1f,TGMix(s.LastEyeBlinking,s.EyeBlinking,ts))),0f,1f);Vector4 red=new(TGMix(.1f,1f,eye),0,0,1);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"guardEye",head,stone,1f,1f,.5f,.5f,TGColor(red));

        DrawTempleGuardHalo(dl,c,s,canvasMin,ts,head,stone,goldU);
    }

    private static Vector2 TempleGuardRenderStoneDir(RainWorldCreatureInstance c,float ts)
    {
        Vector2 a=Vector2.Lerp(Vector2.Lerp(c.Chunks[1].LastPos,c.Chunks[1].Pos,ts),Vector2.Lerp(c.Chunks[2].LastPos,c.Chunks[2].Pos,ts),.5f);
        Vector2 b=Vector2.Lerp(Vector2.Lerp(c.Chunks[3].LastPos,c.Chunks[3].Pos,ts),Vector2.Lerp(c.Chunks[4].LastPos,c.Chunks[4].Pos,ts),.5f);return TGDir(a,b);
    }
    private static Vector2 TempleGuardRenderArmDir(RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,float ts)
    {
        Vector2 st=TempleGuardRenderStoneDir(c,ts),d=TGDir(c.MainChunk.Pos,Vector2.Lerp(s.LastDanglerMedPos,s.DanglerMedPos,ts));return TGSlerpG(st,d,.6f);
    }
    private static Vector2 TempleGuardRenderConn(RainWorldCreatureInstance c,RainWorldTempleGuardArm a,Vector2 armDir,float ts)
    {Vector2 h=Vector2.Lerp(c.MainChunk.LastPos,c.MainChunk.Pos,ts);return h+armDir*(57-a.Height*27)+TGPerpG(armDir)*((a.Height==0?22f:17f)*(a.Side==0?-1f:1f));}

    private static void DrawTempleGuardArm(ImDrawListPtr dl,RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,RainWorldTempleGuardArm a,Vector2 canvasMin,float ts,Vector2 head,Vector2 stone,Vector2 armDir,uint blackU)
    {
        if(a==null)return;
        Vector2 conn=TempleGuardRenderConn(c,a,armDir,ts);
        Vector2 hand=Vector2.Lerp(a.LastPos,a.Pos,ts);
        float flip=TGMix(a.LastFlip,a.Flip,ts);
        Vector2 elbow=TGInverseKinematic(conn,hand,35f,35f,flip);

        // Exact TempleGuardGraphics.Arm.DrawSprites upper-arm mesh. Vanilla does NOT draw
        // ConnPos -> elbow. It starts at headPos + headDir*10 and runs a six-section Bezier
        // from the head/body into ConnPos, using the IK elbow only as the third control point.
        Vector2 b=head+stone*10f;Vector2[] armVerts=new Vector2[6*4];
        for(int i=0;i<6;i++)
        {
            float f=i/5f;Vector2 ctrl1=Vector2.Lerp(head+stone*50f,conn,.5f);Vector2 aPos=TGBezier(head,ctrl1,elbow,conn,f);
            Vector2 norm=TGDir(aPos,b); // exact (b-a).normalized
            Vector2 perp=TGPerpG(norm);float endCap=Vector2.Distance(aPos,b)/5f;if(i==0||i==5)endCap=0f;const float halfWidth=3f;
            armVerts[i*4]=b-perp*halfWidth+norm*endCap;armVerts[i*4+1]=b+perp*halfWidth+norm*endCap;
            armVerts[i*4+2]=aPos-perp*halfWidth-norm*endCap;armVerts[i*4+3]=aPos+perp*halfWidth-norm*endCap;b=aPos;
        }
        // TriangleMesh.MakeLongMesh(6,false,false): bridge every consecutive cross-section instead of six detached quads.
        DrawVultureLongMeshTriangles(dl,canvasMin,armVerts,_=>blackU);

        Vector2 fore=TGDir(elbow,hand);
        // Preserve the seemingly odd vanilla scaleY exactly: it uses IK elbow -> ConnPos, not elbow -> hand.
        float sy=(Vector2.Distance(elbow,conn)-5f)/38f;
        float sx=(a.Side==0?-1f:1f)*.75f;
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"guardianArm",elbow,fore,sx,sy,.5f,.05f,blackU);
        TryGetCreatureRuntimePalette(out _,out Vector4 black,out _);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"guardianArmB",elbow,fore,sx,sy,.5f,.05f,TGColor(Vector4.Lerp(black,Vector4.One,.5f)));
        for(int i=0;i<a.Beads.Length;i++)
        {
            if(i==a.Cut)continue;float q=i/(float)Math.Max(1,a.Beads.Length-1);Vector4 bc=Vector4.Lerp(Vector4.One,black,Math.Clamp(1.5f-q,0f,1f));Vector2 p=Vector2.Lerp(a.Beads[i].LastPos,a.Beads[i].Pos,ts);DrawVanillaAtlasSpriteRotated(dl,canvasMin,"haloGlyph-1",p,Vector2.UnitY,1f,1f,.5f,.5f,TGColor(bc));
        }
    }

    private static void DrawTempleGuardHalo(ImDrawListPtr dl,RainWorldCreatureInstance c,RainWorldTempleGuardRuntimeState s,Vector2 canvasMin,float ts,Vector2 head,Vector2 stone,uint goldU)
    {
        var h=s.Halo;if(h==null||h.Deactivated)return;Vector2 hp=Vector2.Lerp(h.LastPos,h.Pos,ts);int active=Math.Clamp((int)MathF.Round(TGMix(h.LastSlowRingsActive,h.SlowRingsActive,ts)),2,4);float tele=TGMix(s.LastTelekinesis,s.Telekinesis,ts);float scale=Math.Max(.0001f,core.ImGuiCanvas.ImGuiTileScale/20f);
        // VectorCircle shader sprites: ring radii and alpha 1/radius.
        for(int i=0;i<h.Circles&&i<active*2;i++){float r=RainWorldCreatureRuntime.TempleGuardHaloRad(h,i-.5f,ts,tele);Vector4 gc=new(1.058f,.73f,.368f,Math.Clamp(8f/Math.Max(8f,r),.08f,1f));dl.AddCircle(DevWorldToScreen(hp,canvasMin),r*scale,TGColor(gc),Math.Max(24,(int)(r*.8f)),Math.Max(1f,1.4f*scale));}
        for(int ring=0;ring<h.Glyphs.Length&&ring<active;ring++)
        {
            int n=h.Glyphs[ring].Length;float rot=TGMix(h.Rotation[ring,1],h.Rotation[ring,0],ts);for(int g=0;g<n;g++)
            {
                int glyph=h.Glyphs[ring][g];float gp=TGMix(h.GlyphPositions[ring][g,1],h.GlyphPositions[ring][g,0],ts);float rad=RainWorldCreatureRuntime.TempleGuardHaloRad(h,ring*2-gp,ts,tele);float a=((g/(float)n)+rot)*MathF.PI*2;Vector2 dir=new(MathF.Sin(a),MathF.Cos(a));Vector2 p=hp+dir*rad;string name="haloGlyph"+glyph;DrawVanillaAtlasSpriteRotated(dl,canvasMin,name,p,dir,1f,1f,.5f,.5f,goldU);
            }
        }
        // halo.lines: rotating radial spokes between successive ring radii.
        for(int i=0;i<h.Lines.GetLength(0);i++)
        {
            if(h.Lines[i,2]>=active-1)continue;float a=TGMix(h.Lines[i,1],h.Lines[i,0],ts)*MathF.PI*2;Vector2 d=new(MathF.Sin(a),MathF.Cos(a));float r0=RainWorldCreatureRuntime.TempleGuardHaloRad(h,h.Lines[i,2]-.5f,ts,tele),r1=RainWorldCreatureRuntime.TempleGuardHaloRad(h,h.Lines[i,2]+.5f,ts,tele);dl.AddLine(DevWorldToScreen(hp+d*r0,canvasMin),DevWorldToScreen(hp+d*r1,canvasMin),goldU,Math.Max(1f,scale));
        }
        for(int i=0;i<h.SmallCircles.GetLength(0);i++)
        {
            if(h.SmallCircles[i,3]>=active*2)continue;float a=TGMix(h.SmallCircles[i,1],h.SmallCircles[i,0],ts)*MathF.PI*2;Vector2 d=new(MathF.Sin(a),MathF.Cos(a));float ra=RainWorldCreatureRuntime.TempleGuardHaloRad(h,h.SmallCircles[i,2]-.5f,ts,tele),rb=RainWorldCreatureRuntime.TempleGuardHaloRad(h,h.SmallCircles[i,3]-.5f,ts,tele),r=(ra+rb)*.5f,sz=Math.Max(2f,(rb-ra)/16f*8f);dl.AddCircle(DevWorldToScreen(hp+d*r,canvasMin),sz*scale,goldU,16,Math.Max(1f,scale));
        }
    }
}
