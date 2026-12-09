using System;
using System.Collections.Generic;
using System.Numerics;
using Rain_Editor_Xtreme;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Direct state-machine/raster port of the supplied Assembly-CSharp/SuperStructureProjector.cs.
//
// Assembly anchors kept beside the implementation as requested:
//   SuperStructureProjector.cs:25-49    -> idealGlyphs / idealScanLines / idealCursors.
//   SuperStructureProjector.cs:52-148   -> 95x55 grid, intOffset, 40 Hz drift, visibility, wrap, refill.
//   SuperStructureProjector.cs:203-210  -> _gridOffset and GridPos = p*15 + interpolated gridPos.
//   SuperStructureProjector.cs:245-254  -> every part goes to RoomCamera "Shadows".
//   SuperStructureProjector.cs:300-339  -> ScanLine 2px x 1366/768, two lines 15px apart, pos-camPos.
//   SuperStructureProjector.cs:390-415  -> Cursor guides + GlyphProjection sprite, pos-camPos.
//   SuperStructureProjector.cs:533-547  -> SingleGlyph adds room.cameraPosition then subtracts camPos.
//   SuperStructureProjector.cs:595-615  -> GlyphMatrix same camera rule + odd-size half-cell offset.
//   RoomCamera.cs:768-845               -> final camPos, LevelGraphic overscan, _spriteRect/_screenSize.
//   SunBlocker.cs:14-25,45-51           -> independent 1/255-red 1500x900 sprite in Shadows.
//
// It is NOT a LightSource and it does NOT depend on SunBlock existing. The projector writes black
// glyph/line masks into Shadows; LevelColor.shader decides whether those mask pixels change shadow.
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private sealed class SSPScan
    {
        public bool Alignment;
        public float Pos,LastPos,Speed;
    }

    private sealed class SSPGlyph
    {
        public bool Matrix,Selected;
        public int X,Y,Life,Counter,Procreate=-1;
        public float GlyphCol;
        public int SizeX=1,SizeY=1,MaxX=1,MaxY=1;
    }

    private sealed class SSPCursor
    {
        public int GX,GY,Size;
        public Vector2 Pos,LastPos;
    }

    private sealed class SSPRuntime
    {
        public string Document="";
        public double LastTime=-1,Carry;
        public uint Rng=1;
        public bool Visible=true,Initialized;
        public Vector2 GridPos,LastGridPos,GridSpeed;
        public int IntOffsetX,IntOffsetY;
        public readonly bool[,] Grid=new bool[95,55];
        public readonly List<SSPScan> Scans=new();
        public readonly List<SSPGlyph> Glyphs=new();
        public readonly List<SSPCursor> Cursors=new();
    }

    private readonly SSPRuntime sspRuntime=new();

    private static float SSPNext01(ref uint rng)
    {
        rng=HashFx(rng+0x9E3779B9u);
        return (rng&0x00FFFFFFu)/16777216f;
    }
    private static int SSPRange(ref uint rng,int minInclusive,int maxExclusive)
    {
        if(maxExclusive<=minInclusive)return minInclusive;
        return minInclusive+(int)(SSPNext01(ref rng)*(maxExclusive-minInclusive));
    }
    private static Vector2 SSPRnv(ref uint rng)
    {
        float a=SSPNext01(ref rng)*MathF.PI*2f;
        return new Vector2(MathF.Cos(a),MathF.Sin(a));
    }
    private static Vector2 SSPClampMagnitude(Vector2 v,float max)
    {
        float n=v.Length();return n>max&&n>1e-6f?v*(max/n):v;
    }

    private void SSPReset(LevelDocument doc)
    {
        string key=doc?.FilePath??"";
        Array.Clear(sspRuntime.Grid,0,sspRuntime.Grid.Length);
        sspRuntime.Document=key;
        sspRuntime.LastTime=-1;sspRuntime.Carry=0;
        sspRuntime.Rng=HashFx(unchecked((uint)(key.GetHashCode()))^0x53535052u);
        sspRuntime.Visible=true;sspRuntime.GridPos=sspRuntime.LastGridPos=sspRuntime.GridSpeed=Vector2.Zero;
        sspRuntime.IntOffsetX=SSPRange(ref sspRuntime.Rng,100,1000);
        sspRuntime.IntOffsetY=SSPRange(ref sspRuntime.Rng,100,1000);
        sspRuntime.Scans.Clear();sspRuntime.Glyphs.Clear();sspRuntime.Cursors.Clear();sspRuntime.Initialized=true;
    }

    private static int SSPIdealGlyph(float amount)=>(int)(520f*Math.Clamp(amount,0f,1f));
    private static int SSPIdealScan(LevelDocument doc,float amount)
    {
        int tw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),th=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
        float lerp=(tw*th)+(Math.Max(tw,th)-tw*th)*.5f;
        return (int)(lerp/2000f*10f*Math.Clamp(amount,0f,1f));
    }
    private static int SSPIdealCursor(LevelDocument doc,float amount)
    {
        int tw=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),th=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
        int one=amount>.1f?1:0;
        return Math.Max(one,(int)(tw*th/2000f*1.2f*Math.Clamp(amount,0f,1f)));
    }

    private void SSPAddScan(LevelDocument doc,bool constructorStyle)
    {
        float pw=Math.Max(20f,RainWorldRoomSpace.RuntimeWidth(doc)*20f),ph=Math.Max(20f,RainWorldRoomSpace.RuntimeHeight(doc)*20f);
        bool alignment=SSPNext01(ref sspRuntime.Rng)>ph/(ph+pw);
        float dir=SSPNext01(ref sspRuntime.Rng)<.5f?-1f:1f;
        float basePos=constructorStyle?SSPNext01(ref sspRuntime.Rng)*(alignment?pw:ph):(dir>0?0f:(alignment?pw:ph));
        float speed=(1f+6f*SSPNext01(ref sspRuntime.Rng))*dir;
        sspRuntime.Scans.Add(new SSPScan{Alignment=alignment,Speed=speed,Pos=basePos+MathF.Sign(speed),LastPos=basePos-MathF.Sign(speed)});
    }

    private bool SSPCellFree(int x,int y)=>x>=0&&y>=0&&x<95&&y<55&&!sspRuntime.Grid[x,y];

    private void SSPAddGlyph(int x,int y,bool forceSingle=false)
    {
        x=Math.Clamp(x,0,94);y=Math.Clamp(y,0,54);
        // Assembly AddRandomGlyph does NOT reject an occupied random cell. Glyph constructors
        // overwrite glyphGrid[pos] with themselves while the older glyph may remain in glyphsList.
        // Only Procreate() explicitly searches for an empty neighbour. Preserve that distinction.
        bool matrix=!forceSingle&&SSPNext01(ref sspRuntime.Rng)<.05f;
        var g=new SSPGlyph{X=x,Y=y,Matrix=matrix,GlyphCol=SSPNext01(ref sspRuntime.Rng)};
        if(matrix)
        {
            float a=Math.Clamp(currentSSPAmount,0f,1f);
            g.MaxX=Math.Max(1,(int)Lerp(1f,70f,SSPNext01(ref sspRuntime.Rng)*a));
            g.MaxY=Math.Max(1,(int)Lerp(1f,70f,SSPNext01(ref sspRuntime.Rng)*a));
            // Unity Random.Range(int,int) max is exclusive; malformed max=1 resolves to size 1 here.
            g.SizeX=g.MaxX<=1?1:SSPRange(ref sspRuntime.Rng,1,g.MaxX);
            g.SizeY=g.MaxY<=1?1:SSPRange(ref sspRuntime.Rng,1,g.MaxY);
            g.Life=SSPRange(ref sspRuntime.Rng,10,600);
        }
        else
        {
            g.Life=SSPRange(ref sspRuntime.Rng,10,600);
            g.Procreate=SSPNext01(ref sspRuntime.Rng)>=.5f?(g.Life<=1?-1:SSPRange(ref sspRuntime.Rng,1,g.Life)):-1;
            g.Selected=SSPNext01(ref sspRuntime.Rng)<.02f;
        }
        sspRuntime.Grid[x,y]=true;sspRuntime.Glyphs.Add(g);
    }

    private float currentSSPAmount;

    private void SSPAddRandomGlyph(float amount)
    {
        currentSSPAmount=amount;
        int x=SSPRange(ref sspRuntime.Rng,0,95),y=SSPRange(ref sspRuntime.Rng,0,55);
        SSPAddGlyph(x,y,false);
    }

    private void SSPAddCursor(LevelDocument doc)
    {
        int ex=Math.Max(1,(int)MathF.Floor(RainWorldRoomSpace.RuntimeWidth(doc)*20f/15f)+1);
        int ey=Math.Max(1,(int)MathF.Floor(RainWorldRoomSpace.RuntimeHeight(doc)*20f/15f)+1);
        int gx=SSPRange(ref sspRuntime.Rng,0,ex),gy=SSPRange(ref sspRuntime.Rng,0,ey);
        Vector2 p=new(gx*15f,gy*15f);p+=sspRuntime.GridPos;
        sspRuntime.Cursors.Add(new SSPCursor{GX=gx,GY=gy,Size=SSPRange(ref sspRuntime.Rng,1,4),Pos=p,LastPos=p});
    }

    private void SSPMoveGlyphs(int dx,int dy)
    {
        Array.Clear(sspRuntime.Grid,0,sspRuntime.Grid.Length);
        foreach(var g in sspRuntime.Glyphs)
        {
            g.X=(g.X+dx)%95;if(g.X<0)g.X+=95;
            g.Y=(g.Y+dy)%55;if(g.Y<0)g.Y+=55;
            sspRuntime.Grid[g.X,g.Y]=true;
        }
    }

    private void SSPProcreate(SSPGlyph g,float amount)
    {
        (int x,int y)[] q=new (int x,int y)[4];int n=0;
        int x=g.X,y=g.Y;
        if(SSPCellFree(x+1,y))q[n++]=(x+1,y);
        if(SSPCellFree(x-1,y))q[n++]=(x-1,y);
        if(SSPCellFree(x,y+1))q[n++]=(x,y+1);
        if(SSPCellFree(x,y-1))q[n++]=(x,y-1);
        if(n<=0)return;
        var p=q[SSPRange(ref sspRuntime.Rng,0,n)];currentSSPAmount=amount;SSPAddGlyph(p.x,p.y,true);
    }

    private void SSPStep(LevelDocument doc,IntegratedDevToolsState state,float amount,float power)
    {
        sspRuntime.LastGridPos=sspRuntime.GridPos;
        sspRuntime.GridPos+=sspRuntime.GridSpeed;
        sspRuntime.GridSpeed=SSPClampMagnitude(sspRuntime.GridSpeed+SSPRnv(ref sspRuntime.Rng),5f);
        if(SSPNext01(ref sspRuntime.Rng)<.1f)sspRuntime.Visible=SSPNext01(ref sspRuntime.Rng)<power;

        if(sspRuntime.GridPos.X < -15f){SSPMoveGlyphs(-2,0);sspRuntime.GridPos.X+=30f;sspRuntime.LastGridPos.X+=30f;sspRuntime.IntOffsetX-=2;}
        if(sspRuntime.GridPos.X >  15f){SSPMoveGlyphs( 2,0);sspRuntime.GridPos.X-=30f;sspRuntime.LastGridPos.X-=30f;sspRuntime.IntOffsetX+=2;}
        if(sspRuntime.GridPos.Y < -15f){SSPMoveGlyphs(0,-2);sspRuntime.GridPos.Y+=30f;sspRuntime.LastGridPos.Y+=30f;sspRuntime.IntOffsetY-=2;}
        if(sspRuntime.GridPos.Y >  15f){SSPMoveGlyphs(0, 2);sspRuntime.GridPos.Y-=30f;sspRuntime.LastGridPos.Y-=30f;sspRuntime.IntOffsetY+=2;}
        Vector2 gridDelta=sspRuntime.GridPos-sspRuntime.LastGridPos;

        float pw=Math.Max(20f,RainWorldRoomSpace.RuntimeWidth(doc)*20f),ph=Math.Max(20f,RainWorldRoomSpace.RuntimeHeight(doc)*20f);
        for(int i=sspRuntime.Scans.Count-1;i>=0;i--)
        {
            var q=sspRuntime.Scans[i];q.LastPos=q.Pos;q.Pos+=q.Speed+(q.Alignment?gridDelta.X:gridDelta.Y);
            float max=q.Alignment?pw:ph;
            if((q.Pos < -200f && q.LastPos < -200f && q.Speed<0f)||(q.Pos > max+200f && q.LastPos > max+200f && q.Speed>0f))sspRuntime.Scans.RemoveAt(i);
        }

        int idealGlyph=SSPIdealGlyph(amount);
        for(int i=sspRuntime.Glyphs.Count-1;i>=0;i--)
        {
            var g=sspRuntime.Glyphs[i];g.Counter++;
            if(!g.Matrix && (g.Counter==g.Procreate || (g.Counter==10&&SSPNext01(ref sspRuntime.Rng)>.33333334f&&sspRuntime.Glyphs.Count<idealGlyph)))SSPProcreate(g,amount);
            if(g.Matrix&&SSPNext01(ref sspRuntime.Rng)<.05f)
            {
                if(SSPNext01(ref sspRuntime.Rng)<.5f)g.SizeX=Math.Clamp(g.SizeX+(SSPNext01(ref sspRuntime.Rng)<.5f?-1:1),1,g.MaxX);
                else g.SizeY=Math.Clamp(g.SizeY+(SSPNext01(ref sspRuntime.Rng)<.5f?-1:1),1,g.MaxY);
            }
            if(g.Counter>=g.Life)
            {
                sspRuntime.Grid[g.X,g.Y]=false;sspRuntime.Glyphs.RemoveAt(i);
            }
        }

        int ex=Math.Max(1,(int)MathF.Floor(pw/15f)+1),ey=Math.Max(1,(int)MathF.Floor(ph/15f)+1);
        for(int i=sspRuntime.Cursors.Count-1;i>=0;i--)
        {
            var c=sspRuntime.Cursors[i];c.LastPos=c.Pos;
            Vector2 target=new(c.GX*15f,c.GY*15f);target+=sspRuntime.GridPos;
            c.Pos+=SSPClampMagnitude(target-c.Pos,12f);
            if(SSPNext01(ref sspRuntime.Rng)<.1f)c.GX+=SSPRange(ref sspRuntime.Rng,-1,2);
            if(SSPNext01(ref sspRuntime.Rng)<.1f)c.GY+=SSPRange(ref sspRuntime.Rng,-1,2);
            if(c.GX<0||c.GX>=ex||c.GY<0||c.GY>=ey)sspRuntime.Cursors.RemoveAt(i);
        }

        if(sspRuntime.Scans.Count<SSPIdealScan(doc,amount))SSPAddScan(doc,false);
        if(sspRuntime.Glyphs.Count<idealGlyph)SSPAddRandomGlyph(amount);
        if(sspRuntime.Cursors.Count<SSPIdealCursor(doc,amount))SSPAddCursor(doc);
    }

    private void SSPAdvance(LevelDocument doc,IntegratedDevToolsState state,float amount,double now)
    {
        string key=doc?.FilePath??"";
        if(!sspRuntime.Initialized||!string.Equals(sspRuntime.Document,key,StringComparison.OrdinalIgnoreCase))
        {
            SSPReset(doc);currentSSPAmount=amount;
            int lines=SSPIdealScan(doc,amount),glyphs=SSPIdealGlyph(amount)/2;
            for(int i=0;i<lines;i++)SSPAddScan(doc,true);
            for(int i=0;i<glyphs;i++)SSPAddRandomGlyph(amount);
        }
        if(sspRuntime.LastTime<0)sspRuntime.LastTime=now;
        double ticks=Math.Max(0,now-sspRuntime.LastTime)*40.0+sspRuntime.Carry;
        int steps=Math.Min(12,(int)ticks);sspRuntime.Carry=ticks-steps;sspRuntime.LastTime=now;
        float power=CBRoomElectricPower(state,now);
        for(int i=0;i<steps;i++)SSPStep(doc,state,amount,power);
    }

    private static void SSPAddScreenQuad(List<ColorVertex> v,List<ushort> ind,Vector2 a,Vector2 b,Vector2 c,Vector2 d,Vector4 col,float targetW,float targetH)
    {
        ushort k=(ushort)v.Count;
        v.Add(new ColorVertex(ProjectorTargetToClip(a,targetW,targetH),col));
        v.Add(new ColorVertex(ProjectorTargetToClip(b,targetW,targetH),col));
        v.Add(new ColorVertex(ProjectorTargetToClip(c,targetW,targetH),col));
        v.Add(new ColorVertex(ProjectorTargetToClip(d,targetW,targetH),col));
        ind.Add(k);ind.Add((ushort)(k+1));ind.Add((ushort)(k+2));ind.Add(k);ind.Add((ushort)(k+2));ind.Add((ushort)(k+3));
    }

    private bool RenderSuperStructureProjectorSource(CommandList cl,LevelDocument doc,IntegratedDevToolsState state,float amount,float camX,float camY,int W,int H,RuntimeAtmosphereLayer at)
    {
        amount=Math.Clamp(amount,0f,1f);
        // Room.Loaded constructs SuperStructureProjector solely from this RoomEffect. There is no
        // SuperStructureProjector -> SunBlock dependency in the Assembly. SunBlock merely contributes
        // its 1/255 red Shadows substrate when present, which changes what the black projector masks
        // do inside LevelColor's two _GrabTexture tests. Never suppress projector runtime without it.
        bool sunBlock=IntegratedDevToolsRuntime.GetEffect("SunBlock")!=null;
        if(amount<=0f)return false;

        // Coordinate reconstruction from Assembly-CSharp instead of "ProjectedStars parity".
        // RoomCamera.cs:768-797 makes final camPos ~= room.cameraPosition + (17,18) - .02.
        // levelGraphic itself is then drawn at room.cameraPosition-camPos (821-824). RVE's pre-Level
        // texture is the 1400x800 LevelGraphic domain, so embedding a vanilla screen-space sprite into
        // that target adds the same gameplay origin back:
        //
        //   Scan/Cursor target = (world - finalCamPos) + gameplayOrigin = world - roomCameraPosition
        //   Glyph target       = (grid + roomCameraPosition - finalCamPos) + gameplayOrigin = grid
        //
        // The failed 0.3.283 path subtracted the origin but never added it back, shifting every mask.
        float screenW=ProjectorScreenWidth(W),screenH=ProjectorScreenHeight(H);
        Vector2 gameplayOrigin=ProjectorGameplayOrigin(W,H);
        float originX=gameplayOrigin.X,originY=gameplayOrigin.Y;
        LightingDebugLog.ThrottleInterpolated("projector-screen-map",.75,"PROJECTOR-SCREEN-MAP",$"target={W}x{H} gameplay={screenW:0.##}x{screenH:0.##} embeddedOrigin={originX:0.##},{originY:0.##} roomCamera={camX:0.##},{camY:0.##} rule=Assembly-pos-minus-camPos-plus-origin");

        SSPAdvance(doc,state,amount,at?.RuntimeTime??0.0);
        float debugPower=CBRoomElectricPower(state,at?.RuntimeTime??0.0);
        LightingDebugLog.ThrottleInterpolated("projector-state",.75,"PROJECTOR-STATE",$"amount={amount:0.###} sunBlock={sunBlock} visible={sspRuntime.Visible} electricPower={debugPower:0.###} glyphs={sspRuntime.Glyphs.Count}/{SSPIdealGlyph(amount)} scans={sspRuntime.Scans.Count}/{SSPIdealScan(doc,amount)} cursors={sspRuntime.Cursors.Count}/{SSPIdealCursor(doc,amount)} carry={sspRuntime.Carry:0.###} grid={sspRuntime.GridPos.X:0.##},{sspRuntime.GridPos.Y:0.##} cam={camX:0.##},{camY:0.##} target={W}x{H}");
        if(!sspRuntime.Visible)
        {
            LightingDebugLog.Throttle("projector-hidden",.75,"PROJECTOR-SKIP","state machine visibility gate is false; no mask submitted this frame");
            return false;
        }
        float ts=(float)Math.Clamp(sspRuntime.Carry,0.0,1.0);
        Vector2 grid=Vector2.Lerp(sspRuntime.LastGridPos,sspRuntime.GridPos,ts);
        var v=new List<ColorVertex>(Math.Max(64,sspRuntime.Scans.Count*8+sspRuntime.Cursors.Count*16));
        var ii=new List<ushort>(Math.Max(96,sspRuntime.Scans.Count*12+sspRuntime.Cursors.Count*24));
        Vector4 black=new(0,0,0,1);

        // ScanLine.DrawSprites: exactly two 2px lines, separated by 15px, screen-sized orthogonally.
        foreach(var s in sspRuntime.Scans)
        {
            float p=Lerp(s.LastPos,s.Pos,ts);
            for(int k=0;k<2;k++)
            {
                float q=p+15f*k;
                if(s.Alignment)
                {
                    // SuperStructureProjector.cs:329-333: sprite.x=q-camPos.x. Embedded target
                    // adds gameplayOrigin.x back, so target x=q-roomCameraPosition.x.
                    float sx=q-camX;
                    SSPAddScreenQuad(v,ii,new(sx-1,originY),new(sx+1,originY),new(sx+1,originY+screenH),new(sx-1,originY+screenH),black,W,H);
                }
                else
                {
                    // SuperStructureProjector.cs:334-337, same derivation on Y.
                    float sy=q-camY;
                    SSPAddScreenQuad(v,ii,new(originX,sy-1),new(originX+screenW,sy-1),new(originX+screenW,sy+1),new(originX,sy+1),black,W,H);
                }
            }
        }

        // Cursor: four black guide lines and one GlyphProjection rectangle.
        foreach(var c in sspRuntime.Cursors)
        {
            Vector2 p=Vector2.Lerp(c.LastPos,c.Pos,ts);
            // SuperStructureProjector.cs:399-415: Cursor pos is room/world-space and subtracts
            // final camPos. Embedded 1400x800 target adds gameplay origin back.
            float sx=p.X-camX,sy=p.Y-camY;
            SSPAddScreenQuad(v,ii,new(sx-1,originY),new(sx+1,originY),new(sx+1,originY+screenH),new(sx-1,originY+screenH),black,W,H);
            SSPAddScreenQuad(v,ii,new(sx+15*c.Size-1,originY),new(sx+15*c.Size+1,originY),new(sx+15*c.Size+1,originY+screenH),new(sx+15*c.Size-1,originY+screenH),black,W,H);
            SSPAddScreenQuad(v,ii,new(originX,sy-1),new(originX+screenW,sy-1),new(originX+screenW,sy+1),new(originX,sy+1),black,W,H);
            SSPAddScreenQuad(v,ii,new(originX,sy+15*c.Size-1),new(originX+screenW,sy+15*c.Size-1),new(originX+screenW,sy+15*c.Size+1),new(originX,sy+15*c.Size+1),black,W,H);
        }
        DrawShapes(cl,v,ii);
        LightingDebugLog.ThrottleInterpolated("projector-lines",.75,"PROJECTOR-LINES",$"shapeVertices={v.Count} shapeIndices={ii.Count} scans={sspRuntime.Scans.Count} cursors={sspRuntime.Cursors.Count} DrawShapesCalled={(v.Count>0&&ii.Count>0)}");

        Vector2 gridOffset=grid+new Vector2(0,-1)+new Vector2(sspRuntime.IntOffsetX,sspRuntime.IntOffsetY)*15f;
        ResourceSet glyphSet=BeginProjectorGlyphPass(cl,W,H,gridOffset);
        bool glyphDrew=false;
        if(glyphSet!=null)
        {
            foreach(var g in sspRuntime.Glyphs)
            {
                // SuperStructureProjector.cs:543-547 / 605-615: Glyph adds the room camera position
                // before subtracting final camPos. Embedding back into LevelGraphic target cancels the
                // gameplay origin, leaving exactly GridPos in target pixels.
                Vector2 p=new Vector2(g.X*15f+grid.X,g.Y*15f+grid.Y);
                if(!g.Matrix)
                {
                    glyphDrew|=DrawProjectorGlyphQuad(cl,p,p+new Vector2(15f,15f),new Vector4(g.Selected?1f:0f,0,0,1),W,H,glyphSet);
                }
                else
                {
                    if((g.SizeX&1)==1)p.X-=7.5f;if((g.SizeY&1)==1)p.Y-=7.5f;
                    float ww=g.SizeX*15f,hh=g.SizeY*15f,alpha=Math.Clamp((g.Life-g.Counter)/(float)Math.Max(1,g.Life)*.5f,0f,.5f);
                    glyphDrew|=DrawProjectorGlyphQuad(cl,p-new Vector2(ww*.5f,hh*.5f),p+new Vector2(ww*.5f,hh*.5f),new Vector4(0,0,g.GlyphCol,alpha),W,H,glyphSet);
                }
            }
            foreach(var c in sspRuntime.Cursors)
            {
                Vector2 wp=Vector2.Lerp(c.LastPos,c.Pos,ts);
                // Cursor does NOT add room.cameraPositions (Assembly lines 409-415).
                Vector2 p=new(wp.X-camX,wp.Y-camY);
                glyphDrew|=DrawProjectorGlyphQuad(cl,p,p+new Vector2(15f*c.Size,15f*c.Size),Vector4.One,W,H,glyphSet);
            }
        }
        else RuntimeObjectLog.WriteOnce("PROJECTOR-GLYPH-ASSET-MISSING","SuperStructureProjector","Resources/Atlases/glyphs","GlyphProjection.shader","The installed Rain World glyphs Texture2D could not be decoded. ScanLine/Cursor masks still render; no generated glyph substitute is used.");

        bool any=v.Count>0||glyphDrew;
        LightingDebugLog.ThrottleInterpolated("projector-result",.75,"PROJECTOR-RESULT",$"glyphSet={(glyphSet!=null)} glyphDrew={glyphDrew} lineMask={(v.Count>0)} returnedAny={any} spriteCursor={spriteDrawCursor} sunBlock={sunBlock}");
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","SuperStructureProjector","RoomEffect","Assembly-CSharp/SuperStructureProjector.cs:25-148,203-210,245-254,300-339,390-415,533-547,595-615 + RoomCamera.cs:768-845 + GlyphProjection.shader:87-108",$"0.3.284 direct source port: SunBlock substrate={(sunBlock?"yes":"no")}; visible={sspRuntime.Visible}; Amount={amount:0.###}; glyphs={sspRuntime.Glyphs.Count}/{SSPIdealGlyph(amount)}; scans={sspRuntime.Scans.Count}/{SSPIdealScan(doc,amount)}; cursors={sspRuntime.Cursors.Count}/{SSPIdealCursor(doc,amount)}; target mapping derived from final camPos + embedded gameplay origin; black Shadows mask only");
        return any;
    }
}
