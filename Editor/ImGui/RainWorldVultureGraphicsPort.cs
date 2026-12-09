using System;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    private static Vector4 VultureHsl(float h,float s,float l)
    {
        h=h-MathF.Floor(h);s=Math.Clamp(s,0f,1f);l=Math.Clamp(l,0f,1f);
        if(s<=.00001f)return new Vector4(l,l,l,1f);
        float q=l<.5f?l*(1f+s):l+s-l*s,p=2f*l-q;
        float H(float t){t-=MathF.Floor(t);if(t<1f/6f)return p+(q-p)*6f*t;if(t<.5f)return q;if(t<2f/3f)return p+(q-p)*(2f/3f-t)*6f;return p;}
        return new Vector4(H(h+1f/3f),H(h),H(h-1f/3f),1f);
    }

    private static uint VultureColor(Vector4 x)
    {
        byte r=(byte)Math.Clamp((int)MathF.Round(x.X*255f),0,255),g=(byte)Math.Clamp((int)MathF.Round(x.Y*255f),0,255),b=(byte)Math.Clamp((int)MathF.Round(x.Z*255f),0,255),a=(byte)Math.Clamp((int)MathF.Round(x.W*255f),0,255);
        return (uint)(a<<24|b<<16|g<<8|r);
    }

    private static Vector4 VultureLerpColor(Vector4 a,Vector4 b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static float VultureLerpScalar(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static Vector2 VultureDir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.00001f?d/l:Vector2.UnitY;}
    private static Vector2 VulturePerp(Vector2 v)=>new(-v.Y,v.X);
    private static Vector2 VultureRotate(Vector2 v,float degrees){float a=degrees*MathF.PI/180f,c=MathF.Cos(a),s=MathF.Sin(a);return new Vector2(v.X*c-v.Y*s,v.X*s+v.Y*c);}

    private static bool DrawVanillaAtlasSpriteRotated(ImDrawListPtr dl,Vector2 canvasMin,string name,Vector2 pos,Vector2 up,float scaleX,float scaleY,float anchorX,float anchorY,uint tint)
    {
        if(creatureAtlasCache==null||renderer==null||core==null)return false;
        string root=core.ImGuiGetRainWorldRoot()??string.Empty;
        if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase)){DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
        if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)
        {
            RuntimeObjectLog.WriteOnce("CREATURE-ATLAS-MISSING",name,"VultureGraphics","FutileAtlas","Exact Vulture sprite skipped; no generated/fake replacement is used");
            return false;
        }
        if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding)){binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
        float ul=up.Length();up=ul>.00001f?up/ul:Vector2.UnitY;Vector2 right=new(up.Y,-up.X);
        float tx=-anchorX*e.SourceW,ty=-anchorY*e.SourceH,lx=tx+e.RectX,ly=ty+(e.SourceH-e.RectY-e.RectH);
        Vector2 tl=pos+right*(lx*scaleX)+up*((ly+e.RectH)*scaleY);
        Vector2 tr=pos+right*((lx+e.RectW)*scaleX)+up*((ly+e.RectH)*scaleY);
        Vector2 br=pos+right*((lx+e.RectW)*scaleX)+up*(ly*scaleY);
        Vector2 bl=pos+right*(lx*scaleX)+up*(ly*scaleY);
        dl.AddImageQuad(binding,DevWorldToScreen(tl,canvasMin),DevWorldToScreen(tr,canvasMin),DevWorldToScreen(br,canvasMin),DevWorldToScreen(bl,canvasMin),new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V1),new Vector2(e.U1,e.V0),new Vector2(e.U0,e.V0),tint);
        return true;
    }

    // Exact TriangleMesh.MakeLongMesh topology used by VultureGraphics.
    // Rain World does NOT draw each tentacle/body segment as an isolated quad: the
    // MakeLongMesh triangle list also bridges the end cross-section of segment N to
    // the start cross-section of segment N+1.  Omitting those bridge triangles leaves
    // visible cuts at every BodyChunk/TentacleChunk seam.
    private static Vector2[] BuildVultureLongMeshVertices(Vector2 root,Vector2[] points,Func<int,float> radius)
    {
        if(points==null||points.Length==0)return Array.Empty<Vector2>();
        Vector2[] verts=new Vector2[points.Length*4];
        Vector2 prev=root;float prevRad=radius(-1);
        for(int i=0;i<points.Length;i++)
        {
            Vector2 a=points[i];
            Vector2 dir=VultureDir(prev,a);
            Vector2 perp=VulturePerp(dir);
            float overlap=Vector2.Distance(a,prev)/5f; // VultureGraphics DrawSprites num3/num8/num12
            float rad=radius(i);
            float joinRad=(prevRad+rad)*.5f;
            verts[i*4+0]=prev-perp*joinRad+dir*overlap;
            verts[i*4+1]=prev+perp*joinRad+dir*overlap;
            verts[i*4+2]=a-perp*rad-dir*overlap;
            verts[i*4+3]=a+perp*rad-dir*overlap;
            prev=a;prevRad=rad;
        }
        return verts;
    }

    private static void DrawVultureLongMeshTriangles(ImDrawListPtr dl,Vector2 canvasMin,Vector2[] verts,Func<int,uint> triangleColor)
    {
        if(verts==null||verts.Length<4)return;
        // TriangleMesh.MakeLongMesh(segments,false,...) produces the consecutive
        // triangles (0,1,2), (1,2,3), (2,3,4), ... through the final pair.
        // This is what physically stitches adjacent four-vertex sections together.
        int triCount=verts.Length-2;
        for(int t=0;t<triCount;t++)
        {
            uint c=triangleColor(t);
            dl.AddTriangleFilled(
                DevWorldToScreen(verts[t],canvasMin),
                DevWorldToScreen(verts[t+1],canvasMin),
                DevWorldToScreen(verts[t+2],canvasMin),c);
        }
    }

    private static void DrawVultureStrip(ImDrawListPtr dl,Vector2 canvasMin,Vector2 root,Vector2[] points,Func<int,float> radius,uint color)
    {
        Vector2[] verts=BuildVultureLongMeshVertices(root,points,radius);
        DrawVultureLongMeshTriangles(dl,canvasMin,verts,_=>color);
    }

    private static void DrawVultureStripGradient(ImDrawListPtr dl,Vector2 canvasMin,Vector2 root,Vector2[] points,Func<int,float> radius,Func<int,uint> color)
    {
        Vector2[] verts=BuildVultureLongMeshVertices(root,points,radius);
        DrawVultureLongMeshTriangles(dl,canvasMin,verts,t=>color(Math.Clamp(t/4,0,Math.Max(0,points.Length-1))));
    }

    private static float VultureGraphicsSCurve(float x,float k)
    {
        x=x*2f-1f;
        if(x<0f){x=MathF.Abs(1f+x);return k*x/(k-x+1f)*.5f;}
        k=-1f-k;return .5f+k*x/(k-x+1f)*.5f;
    }

    private static float VultureTentacleContour(float x,float flyingMode)
    {
        float L(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
        float I(float a,float b,float v)=>Math.Abs(b-a)<.00001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
        float a1=L(.45f,.1f,flyingMode),n1=L(.51f,.25f,flyingMode),a2=L(.85f,.4f,flyingMode),n2=L(6.5f,5.5f,flyingMode),a3=L(.5f,.35f,flyingMode),n3=L(.85f,0f,flyingMode);
        float n4=n3+(1f-n3)*MathF.Cos(I(n1,1.2f,x)*MathF.PI*.5f);
        if(x<a1)return n2*a3;
        if(x<n1)return n2*L(a3,1f,VultureGraphicsSCurve(I(a1,n1,x),.1f));
        return x<a2?n2*n4:n2*L(.5f,1f,MathF.Cos(MathF.Pow(I(a2,1f,x),4f)*MathF.PI*.5f))*n4;
    }

    private static Vector4 VultureFeatherColor(RainWorldVultureRuntimeState s,RainWorldVultureFeatherRuntime f)
    {
        float bSat=s.ColorBS,bLight=s.ColorBL;
        float t=Math.Clamp(MathF.Cos(MathF.Pow(f.WingPosition,.75f)*MathF.PI),0f,1f); // Mathf.Lerp clamps t.
        float h=s.ColorBH+(s.ColorAH-s.ColorBH)*t, sat=bSat+(s.ColorAS-bSat)*t, light=bLight+(s.ColorAL-bLight)*t;
        Vector4 c=VultureHsl(h,sat,light);
        float alpha=(.2f+.4f*Math.Clamp(MathF.Cos(MathF.Pow(f.WingPosition,1.7f)*MathF.PI),0f,1f))*((f.ExtendedFac+1f)*.5f)*(1f-f.BrokenColor);
        c.W=Math.Clamp(alpha,0f,1f);return c;
    }

    private static Vector2 VultureFeatherConnected(RainWorldCreatureInstance c,RainWorldVultureRuntimeState s,int wingIndex,RainWorldVultureFeatherRuntime f)
    {
        var wing=s.Wings[wingIndex];float wp=f.WingPosition*wing.Pos.Length;int prev=Math.Clamp((int)MathF.Floor(wp),0,wing.Pos.Length-1),next=Math.Clamp(prev+1,0,wing.Pos.Length-1);float q=wp-MathF.Floor(wp);
        Vector2 p=wing.Pos[prev],n=wing.Pos[next];return Vector2.Lerp(p,n,q);
    }

    private static void DrawVanillaVulture(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c.Vulture;if(s==null||c.Chunks.Count<5)return;
        string[] assets=s.IsKing?new[]{"KrakenBody","KrakenShield0","KrakenFeather","KrakenFeatherColor",$"KrakenHead{s.HeadGraphic}",$"KrakenEyes{s.HeadGraphic}",$"KrakenMask{s.HeadGraphic}",$"KrakenArrow{s.HeadGraphic}","KrakenTusk0","KrakenTusk1","KrakenTusk2","Circle20"}:new[]{"KrakenBody","KrakenShield0","KrakenFeather","KrakenFeatherColor",$"KrakenHead{s.HeadGraphic}",$"KrakenEyes{s.HeadGraphic}",$"KrakenMask{s.HeadGraphic}","KrakenTusk0","KrakenTusk1","KrakenTusk2"};
        creatureAtlasCache?.PrepareMany(assets);
        Vector4 fog,black;float darkness;
        if(rainWorldRuntimeRenderer==null||!rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out fog,out black,out darkness)){fog=new Vector4(.45f,.45f,.45f,1f);black=new Vector4(.05f,.05f,.05f,1f);darkness=.5f;}
        Vector4 colorA=VultureHsl(s.ColorAH,s.ColorAS,s.ColorAL),colorB=VultureHsl(s.ColorBH,s.ColorBS,s.ColorBL);
        float dark=Math.Clamp(darkness,0f,1f);Vector4 rgbBlack=new(0,0,0,1);
        uint blackCol=VultureColor(black),appendageCol=VultureColor(VultureLerpColor(VultureLerpColor(black,colorA,.55f),black,dark));
        uint maskCol=VultureColor(VultureLerpColor(VultureLerpColor(colorA,Vector4.One,.35f),black,dark));
        uint backShieldCol=VultureColor(VultureLerpColor(VultureLerpColor(colorA,black,.85f),black,dark));
        uint frontShieldCol=VultureColor(VultureLerpColor(VultureLerpColor(colorA,black,.55f),black,dark));
        uint eyeCol=VultureColor(VultureLerpColor(VultureLerpColor(colorB,rgbBlack,s.IsKing?.4f:.6f),black,dark));

        // VultureGraphics appendage meshes are behind the body.
        for(int side=0;side<2;side++)
        {
            Vector2 root=Vector2.Lerp(c.Chunks[0].Pos,c.Chunks[2+side].Pos,.45f);Vector2[] pts=s.Appendages[side].ToArray();
            DrawVultureStripGradient(dl,canvasMin,root,pts,
                i=>i<0?10f:(i<s.AppendageStretchedRad[side].Count?s.AppendageStretchedRad[side][i]:2f),
                i=>
                {
                    float den=Math.Max(24,Math.Max(1,pts.Length*2-1));float q=MathF.Pow(Math.Clamp(((Math.Max(0,i)*2f)/den-.15f)/(.7f-.15f),0f,1f),.5f);
                    return VultureColor(VultureLerpColor(VultureLerpColor(black,colorA,q),black,dark));
                });
        }

        // Wing tentacle long meshes + exact Futile feather sprites.
        for(int w=0;w<2;w++)
        {
            var wing=s.Wings[w];
            DrawVultureStrip(dl,canvasMin,c.Chunks[2+w].Pos,wing.Pos,i=>
            {
                if(i<0)return 10f;
                float stretchedFac=(i>=0&&i<wing.StretchedFac.Length)?wing.StretchedFac[i]:1f;
                float sf=Math.Clamp(MathF.Pow(Math.Max(.001f,stretchedFac),.35f),.5f,1.5f);
                return VultureTentacleContour((i+.5f)/wing.Pos.Length,wing.FlyingMode)*sf*(s.IsKing?1.2f:1f);
            },blackCol);
            foreach(var f in s.Feathers[w])
            {
                Vector2 connected=VultureFeatherConnected(c,s,w,f),up=VultureDir(f.Pos,connected);
                float scaleX=(3f+(f.Width-3f)*Math.Clamp((f.ExtendedFac+wing.FlyingMode)*.5f,0f,1f))/9f*(w==0?1f:-1f)*(s.IsKing?1.3f:1f);
                float scaleY=Vector2.Distance(connected,f.Pos)/107f;
                DrawVanillaAtlasSpriteRotated(dl,canvasMin,"KrakenFeather",connected,up,scaleX,scaleY,.5f,.97f,blackCol);
                DrawVanillaAtlasSpriteRotated(dl,canvasMin,"KrakenFeatherColor",connected,up,scaleX,scaleY,.5f,.97f,VultureColor(VultureLerpColor(VultureFeatherColor(s,f),black,dark)));
            }
        }

        Vector2 bodyUp=VultureDir(c.Chunks[0].Pos,c.Chunks[1].Pos),bodyPos=Vector2.Lerp(c.Chunks[1].Pos,c.Chunks[0].Pos,.5f);
        // Back shields.
        for(int i=0;i<2;i++)
        {
            Vector2 p=Vector2.Lerp(s.Shells[i*2,0],s.Shells[i*2+1,0],.1f);Vector2 up=VultureDir(s.Shells[i*2+1,0],s.Shells[i*2,0]);
            float sm=VultureLerpScalar(s.ShellModes[i,0],s.Wings[i].FlyingMode,.35f);
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"KrakenShield0",p,up,(i==0?1f:-1f)*(s.IsKing?1.15f:1f),VultureLerpScalar(1f,1.2f,sm)*(s.IsKing?1.15f:1f),.5f,1f,backShieldCol);
        }
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"KrakenBody",bodyPos,bodyUp,s.IsKing?1.2f:1f,s.IsKing?1.2f:1f,.5f,.5f,blackCol);
        // Front shields.
        for(int i=0;i<2;i++)
        {
            Vector2 p=Vector2.Lerp(s.Shells[i*2,0],s.Shells[i*2+1,0],.1f);Vector2 up=VultureDir(s.Shells[i*2+1,0],s.Shells[i*2,0]);
            float sm=VultureLerpScalar(s.ShellModes[i,0],s.Wings[i].FlyingMode,.35f);
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"KrakenShield0",p,up,(i==0?1f:-1f)*(s.IsKing?1.15f:1f),VultureLerpScalar(1f,.5f,sm)*(s.IsKing?1.15f:1f),.5f,1f,frontShieldCol);
        }

        Vector2 head=c.Chunks[4].Pos,neckTip=s.Neck[^1],headRaw=VultureDir(neckTip,head);
        // VultureGraphics.DrawSprites neck: final segment is blended halfway into the head and pulled
        // back by five pixels for the normal Vulture. The remaining radii are 5,5,5,7 with root 8.
        Vector2[] neckDraw=(Vector2[])s.Neck.Clone();
        neckDraw[^1]=Vector2.Lerp(neckDraw[^1],head,.5f)-headRaw*(s.IsKing?1f:5f);
        DrawVultureStrip(dl,canvasMin,c.Chunks[0].Pos,neckDraw,i=>
        {
            if(i<0)return s.IsKing?11f:8f;float baseRad=i==neckDraw.Length-1?7f:(s.IsKing?6f:5f);float sf=i<s.NeckStretchedFac.Length?Math.Clamp(MathF.Pow(Math.Max(.001f,s.NeckStretchedFac[i]),.5f),.5f,1.5f):1f;return baseRad*sf;
        },blackCol);

        float aimDeg=MathF.Atan2(headRaw.Y,headRaw.X)*180f/MathF.PI-90f;
        float num1=(8-s.HeadGraphic)*MathF.Sign(aimDeg)*22.5f;
        Vector2 headUp=VultureRotate(headRaw,-num1);float flip=aimDeg>0?-1f:1f;

        // Sprite index order in VultureGraphics is important: Head -> Tusks -> Eyes -> Mask.
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"KrakenHead{s.HeadGraphic}",head,headUp,flip*(s.IsKing?1.15f:1f),s.IsKing?1.15f:1f,.5f,.5f,blackCol);

        float bodyAim=MathF.Atan2(bodyUp.Y,bodyUp.X)*180f/MathF.PI-90f;
        float delta=aimDeg-bodyAim;while(delta>180f)delta-=360f;while(delta<-180f)delta+=360f;
        float tusksStuck=s.SnapFrames<=0?Math.Clamp(s.TuskCharge,0f,1f):1f;
        bool snapping=s.SnapFrames>0&&s.SnapFrames<=21;
        for(int i=0;i<2;i++)
        {
            float side=i==0?-1f:1f;
            float n=side*MathF.Sqrt(MathF.Abs(MathF.Cos(delta*MathF.PI/180f)))*(MathF.Abs(delta)>90f?-1f:1f);
            Vector2 tuskSide=VulturePerp(headRaw)*n;
            float axialT=snapping?0f:tusksStuck;
            Vector2 conn=head+headRaw*VultureLerpScalar(7f,-13f,axialT)+tuskSide*VultureLerpScalar(4f,9f,tusksStuck);
            int variant=Math.Clamp((int)MathF.Round(MathF.Abs(s.TuskRotations[i])),0,2);
            Vector2 tuskUp=VultureDir(s.Tusks[i],conn);float sx=s.TuskRotations[i]<0f?1f:-1f;
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"KrakenTusk{variant}",conn,tuskUp,sx,1f,.5f,1f,blackCol);
        }
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"KrakenEyes{s.HeadGraphic}",head,headUp,flip*(s.IsKing?1.15f:1f),s.IsKing?1.15f:1f,.5f,.5f,eyeCol);
        if(s.Mask){DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"KrakenMask{s.HeadGraphic}",head,headUp,flip*(s.IsKing?1.15f:1f),s.IsKing?1.15f:1f,.5f,.5f,maskCol);if(s.IsKing)DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"KrakenArrow{s.HeadGraphic}",head,headUp,flip*1.15f,1.15f,.5f,.5f,maskCol);}
        if(s.IsKing)DrawKingVultureExtras(dl,c,canvasMin,blackCol,maskCol,colorA,colorB);
    }

    private static void DrawKingVultureExtras(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin,uint blackCol,uint armorCol,Vector4 colorA,Vector4 colorB)
    {
        var s=c.Vulture;var k=s?.KingTusks;if(s==null||k==null)return;
        // VultureGraphics king neck tubes: two 15-segment procedural meshes, exactly like vanilla (no image asset).
        for(int side=0;side<2;side++)
        {
            Vector2[] pts=new Vector2[15];for(int i=0;i<15;i++)pts[i]=s.NeckTubes[side,i,0];
            DrawVultureStrip(dl,canvasMin,c.Chunks[4].Pos,pts,i=>i<0?2.5f:((i%3)==0?2.5f:1.5f),blackCol);
        }
        for(int side=0;side<2;side++)DrawKingTusk(dl,c,canvasMin,s,k,k.Tusks[side],blackCol,armorCol,colorB);
    }

    private static void DrawKingTusk(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin,RainWorldVultureRuntimeState s,RainWorldKingTusksRuntime owner,RainWorldKingTuskRuntime t,uint blackCol,uint armorCol,Vector4 colorB)
    {
        Vector2 head=c.Chunks[4].Pos,headDir=VultureDir(s.Neck[^1],head),perp=VulturePerp(headDir);float side=t.Side==0?-1f:1f;
        Vector2 cp0=t.ChunkPoints[0,0],cp1=t.ChunkPoints[1,0],center=(cp0+cp1)*.5f,v3=VultureDir(cp1,cp0),p3=VulturePerp(v3);
        Vector2[] pts=new Vector2[15];for(int i=0;i<15;i++){float f=i/14f;float bend=MathF.Sin(MathF.Pow(f,.85f)*MathF.PI*2f)*MathF.Pow(1f-f,2f);float prof=-MathF.Cos(MathF.Pow(f,.85f)*MathF.PI*2.5f)*MathF.Pow(1f-f,3f);pts[i]=center+v3*VultureLerpScalar(-30f,60f,f)+p3*(bend*20f*side)+p3*(prof*7f*side);}
        Vector2 root=center-v3*35f-p3*(side*15f);DrawVultureStripGradient(dl,canvasMin,root,pts,i=>{float f=Math.Clamp(i,0,14)/14f;float profile=MathF.Abs(side);return .5f+2f*MathF.Pow(Math.Clamp(MathF.Sin(MathF.Pow(f,VultureLerpScalar(.65f,.5f,profile))*MathF.PI),0f,1f),1.2f-.3f*profile);},_=>blackCol);
        // KingTusk shader is a detail overlay on the exact same TriangleMesh; approximate palette tint only,
        // never replace it with an invented sprite.
        DrawVultureStripGradient(dl,canvasMin,root,pts,i=>{float f=Math.Clamp(i,0,14)/14f;return Math.Max(.2f,.6f*(1f-f));},_=>armorCol);
        if(t.WireLoose>0.001f){Vector2[] wire=new Vector2[20];for(int i=0;i<20;i++)wire[i]=t.Wire[i,0];DrawVultureStrip(dl,canvasMin,head,wire,_=>1f,blackCol);}
        // Neck lump in KingTusks.InitiateSprites is the real Circle20 Futile element.
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",head-headDir*10f,headDir,.6f,Math.Max(.2f,(Vector2.Distance(head,center)+4f)/20f),.5f,0f,blackCol);
        float laser=t.Mode==RainWorldKingTuskMode.Charging?(t.ModeCounter%6<3?1f:0f):t.LaserAlpha;
        if(laser>.01f)
        {
            Vector2 origin=head+headDir*15f+perp*(side*7f),aim=t.Mode==RainWorldKingTuskMode.Charging&&owner.TargetId>=0?VultureDir(origin,owner.PreyPos):VultureDir(origin,cp0);Vector2 end=origin+aim*550f;
            uint lc=VultureColor(new Vector4(VultureHsl(s.ColorBH,1f,.5f).X,VultureHsl(s.ColorBH,1f,.5f).Y,VultureHsl(s.ColorBH,1f,.5f).Z,Math.Clamp(laser,0f,1f)));
            dl.AddLine(DevWorldToScreen(origin,canvasMin),DevWorldToScreen(end,canvasMin),lc,1f);
        }
    }

}
