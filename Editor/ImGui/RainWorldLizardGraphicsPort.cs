using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    internal static bool TryGetCreatureRuntimePalette(out Vector4 fog,out Vector4 black,out float darkness)
    {
        if(rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out fog,out black,out darkness))return true;fog=new Vector4(.45f,.45f,.45f,1f);black=new Vector4(.04f,.04f,.04f,1f);darkness=.5f;return false;
    }
    internal static bool TrySampleCreatureRoomColor(Vector2 world,out Vector4 color)
    {
        if(rainWorldRuntimeRenderer!=null&&rainWorldRuntimeRenderer.TryPixelColorAtWorld(world,out color))return true;color=Vector4.One;return false;
    }
    private static uint LizardU32(Vector4 x)
    {
        byte r=(byte)Math.Clamp((int)MathF.Round(x.X*255f),0,255),g=(byte)Math.Clamp((int)MathF.Round(x.Y*255f),0,255),b=(byte)Math.Clamp((int)MathF.Round(x.Z*255f),0,255),a=(byte)Math.Clamp((int)MathF.Round(x.W*255f),0,255);
        return (uint)(a<<24|b<<16|g<<8|r);
    }
    private static Vector2 LDir(Vector2 a,Vector2 b){Vector2 d=b-a;float l=d.Length();return l>.0001f?d/l:Vector2.UnitX;}
    private static Vector2 LPerpG(Vector2 d)=>new(-d.Y,d.X);
    private static float LInv(float a,float b,float v)=>Math.Abs(b-a)<.00001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
    private static float LMix(float a,float b,float t)=>a+(b-a)*Math.Clamp(t,0f,1f);
    private static Vector4 LMixC(Vector4 a,Vector4 b,float t)=>Vector4.Lerp(a,b,Math.Clamp(t,0f,1f));

    private static Vector2 LSlerpDir(Vector2 a,Vector2 b,float t)
    {
        a=a.LengthSquared()>.0001f?Vector2.Normalize(a):Vector2.UnitX;b=b.LengthSquared()>.0001f?Vector2.Normalize(b):a;
        float dot=Math.Clamp(Vector2.Dot(a,b),-1f,1f);float ang=MathF.Acos(dot);if(ang<.001f)return Vector2.Normalize(Vector2.Lerp(a,b,t));float sn=MathF.Sin(ang);return a*(MathF.Sin((1-t)*ang)/sn)+b*(MathF.Sin(t*ang)/sn);
    }

    private static Vector2 LBodyPos(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,int p)
    {
        if(p<0||p>3)return c.Center;int index=p<2?1:2;if((p&1)==1)return c.Chunks[index].Pos;
        Vector2 a=c.Chunks[index].Pos;Vector2 next=index==1?c.Chunks[2].Pos:(s.Tail.Count>0?s.Tail[0].Pos:c.Chunks[2].Pos);Vector2 before=c.Chunks[index-1].Pos;
        Vector2 curve=LSlerpDir(a-before,next-a,.35f)*(-.5f*Vector2.Distance(a,before));return a+curve;
    }
    private static float LDisplayRad(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,int i)=>c.Chunks[i].Rad/Math.Max(.01f,s.P.BodyRadFac);

    private static Vector4 LBodyColor(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,Vector4 black,float spineT)
    {
        string t=c.Template.Type;
        if(t=="WhiteLizard")return LMixC(Vector4.One,s.CamoColor,s.CamoAmount);
        if(t=="Salamander")return s.BlackSalamander?LMixC(black,s.EffectColor,.1f):LMixC(new Vector4(.9f,.9f,.95f,1f),s.EffectColor,.06f);
        if(t is "SpitLizard" or "ZoopLizard")
        {
            Vector4 baseC=s.IvarBodyColor==Vector4.Zero?black:s.IvarBodyColor;float bodyFrac=LBodyFraction(c,s);if(spineT<bodyFrac||s.TailColor<=0)return baseC;float tt=MathF.Pow(Math.Clamp(LInv(s.P.TailColorationStart,.95f,LInv(bodyFrac,1f,spineT)),0,1),Math.Max(.01f,s.P.TailColorationExponent))*s.TailColor;return LMixC(baseC,s.EffectColor,tt);
        }
        if(t=="BlizzardLizard")black=new Vector4(.8f,.81f,.84f,1f);
        float bodyFrac2=LBodyFraction(c,s);if(spineT<bodyFrac2||s.TailColor<=0)return black;float q=MathF.Pow(Math.Clamp(LInv(s.P.TailColorationStart,.95f,LInv(bodyFrac2,1f,spineT)),0,1),Math.Max(.01f,s.P.TailColorationExponent))*s.TailColor;return LMixC(black,s.EffectColor,q);
    }
    private static Vector4 LHeadColor(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,Vector4 black)
    {
        string t=c.Template.Type;
        Vector4 head1,head2;
        if(t=="WhiteLizard") { head1=LMixC(Vector4.One,s.CamoColor,s.CamoAmount); head2=LMixC(black,s.CamoColor,s.CamoAmount); }
        else if(t=="Salamander") { head1=head2=s.BlackSalamander?s.EffectColor:LMixC(new Vector4(.9f,.9f,.95f,1f),s.EffectColor,.06f); }
        else if(t=="BlackLizard") { head1=head2=LMixC(black,new Vector4(.5f,.5f,.5f,1f),Math.Clamp(s.BlackHeadLight,0f,1f)); }
        else { head1=black; head2=s.EffectColor; }
        float wave=.5f+.5f*MathF.Sin(s.Blink*MathF.PI*2f);
        float a=1f-MathF.Pow(wave,1.5f+s.Excitement*1.5f);
        Vector4 result=LMixC(head1,head2,a);
        if(t=="BasiliskLizard")result=LMixC(result,s.EffectColor,.7f);
        return result;
    }
    private static Vector3 LRGB2HSL(Vector4 c)
    {
        float max=Math.Max(c.X,Math.Max(c.Y,c.Z)),min=Math.Min(c.X,Math.Min(c.Y,c.Z)),h=0f,l=(max+min)*.5f,d=max-min;
        float sat=d==0?0:d/(1f-MathF.Abs(2f*l-1f));
        if(d>0){if(max==c.X)h=((c.Y-c.Z)/d)%6f;else if(max==c.Y)h=(c.Z-c.X)/d+2f;else h=(c.X-c.Y)/d+4f;h/=6f;if(h<0)h+=1f;}
        return new Vector3(h,sat,l);
    }
    private static Vector4 LHslG(float h,float sat,float l)
    {
        h-=MathF.Floor(h);float cc=(1-MathF.Abs(2*l-1))*sat,x=cc*(1-MathF.Abs((h*6)%2-1)),m=l-cc*.5f;Vector3 v;float q=h*6;
        if(q<1)v=new(cc,x,0);else if(q<2)v=new(x,cc,0);else if(q<3)v=new(0,cc,x);else if(q<4)v=new(0,x,cc);else if(q<5)v=new(x,0,cc);else v=new(cc,0,x);return new(v.X+m,v.Y+m,v.Z+m,1f);
    }
    private static float LBodyFraction(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s)
    {
        float body=11f*s.P.HeadSize*.5f;foreach(var cn in c.Connections)body+=cn.Distance;float tail=0f;foreach(var t in s.Tail)tail+=t.ConnectionRad;return body/Math.Max(.001f,body+tail);
    }

    private static void LDrawPointyLongMesh(ImDrawListPtr dl,Vector2 canvasMin,Vector2[] verts,Func<int,uint> color)
    {
        // Exact TriangleMesh topology used by LizardGraphics for both tail and tongue:
        // (segments-1)*4 consecutive triangles + one pointy-tip triangle.
        if(verts==null||verts.Length<3)return;int segments=verts.Length/4;if(segments<1)return;
        int tri=0;for(int seg=0;seg<segments-1;seg++){int n=seg*4;for(int j=0;j<4;j++,tri++){int a=n+j,b=n+j+1,c=n+j+2;dl.AddTriangleFilled(DevWorldToScreen(verts[a],canvasMin),DevWorldToScreen(verts[b],canvasMin),DevWorldToScreen(verts[c],canvasMin),color(tri));}}
        int last=(segments-1)*4;if(last+2<verts.Length)dl.AddTriangleFilled(DevWorldToScreen(verts[last],canvasMin),DevWorldToScreen(verts[last+1],canvasMin),DevWorldToScreen(verts[last+2],canvasMin),color(tri));
    }

    private static void DrawVanillaLizard(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c.Lizard;if(s==null||c.Chunks.Count<3)return;var p=s.P;
        Vector4 fog,black;float darkness;if(rainWorldRuntimeRenderer==null||!rainWorldRuntimeRenderer.TryGetCurrentRoomPalette(out fog,out black,out darkness)){fog=new(.45f,.45f,.45f,1);black=new(.04f,.04f,.04f,1);darkness=.5f;}
        if(c.Template.Type=="BlizzardLizard")black=new(.8f,.81f,.84f,1f);
        else if(c.Template.Type=="IndigoLizard"){Vector3 ih=LRGB2HSL(s.EffectColor);black=LMixC(LHslG(ih.X,ih.Y,.4f),black,.95f);}
        var assets=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Circle20","pixel","tinyStar","Futile_White"};
        // all 54 arm variants exist as indexed Futile elements; request only the variants in use below after computing them.
        int depthBand=Math.Clamp((int)(MathF.Abs(s.DepthRotation)*3f),0,2);
        foreach(var l in s.Limbs)
        {
            Vector2 anchor=c.Chunks[l.AnchorChunk].Pos;int val=Math.Clamp((int)(Vector2.Distance(l.Pos,anchor)/(4f*p.LimbSize))+1,1,9);val+=9*(2-depthBand);if(l.Index>=2)val+=27;assets.Add(val<10?$"LizardArm_0{val}":$"LizardArm_{val}");assets.Add(val<10?$"LizardArmColor_0{val}":$"LizardArmColor_{val}");
        }
        int hg=Math.Clamp(3-(int)(MathF.Abs(s.HeadDepthRotation)*3.9f),0,3);assets.Add($"LizardJaw{hg}.{p.HeadGraphics[0]}");assets.Add($"LizardLowerTeeth{hg}.{p.HeadGraphics[1]}");assets.Add($"LizardUpperTeeth{hg}.{p.HeadGraphics[2]}");int upperHead=s.OverrideHeadGraphic>=0?s.OverrideHeadGraphic:p.HeadGraphics[3];assets.Add($"LizardHead{hg}.{upperHead}");assets.Add($"LizardEyes{hg}.{p.HeadGraphics[4]}");
        foreach(var co in s.Cosmetics)if(co.Kind is RainWorldLizardCosmeticKind.SpineSpikes or RainWorldLizardCosmeticKind.LongShoulderScales or RainWorldLizardCosmeticKind.LongHeadScales or RainWorldLizardCosmeticKind.TailTuft or RainWorldLizardCosmeticKind.TailFin or RainWorldLizardCosmeticKind.WingScales or RainWorldLizardCosmeticKind.AxolotlGills or RainWorldLizardCosmeticKind.PeachBackFin){assets.Add($"LizardScaleA{co.Graphic}");if(co.Colored)assets.Add($"LizardScaleB{co.Graphic}");}
        foreach(var co in s.Cosmetics)if(co.Kind==RainWorldLizardCosmeticKind.SnowAccumulation)foreach(var n in co.DebrisNames)if(!string.IsNullOrWhiteSpace(n))assets.Add(n);
        assets.Add("LizardBubble0");assets.Add("LizardBubble1");assets.Add("LizardBubble2");assets.Add("LizardBubble3");assets.Add("LizardBubble4");assets.Add("LizardBubble5");assets.Add("LizardBubble6");assets.Add("LizardBubble7");assets.Add("Futile_White");
        if(c.Template.Type=="PeachLizard"){assets.Add("PeachLizardStripes0");assets.Add("PeachLizardStripes1");assets.Add("PeachLizardStripes2");assets.Add("PeachLizardStripes3");}
        creatureAtlasCache?.PrepareMany(assets);

        DrawLizardSmokeEffects(dl,c,canvasMin,black);

        // Cosmetics behind body first: tail fins, wing scales, gecko scales, gills, long shoulder scales.
        DrawLizardCosmetics(dl,c,canvasMin,black,true);

        // Body mesh and 5 Circle20 sprites, following BodyPosition(0..3) and BodyChunkDisplayRad.
        Vector2 headBlend=Vector2.Lerp(c.Chunks[0].Pos,s.Head,.2f);float breath=(MathF.Sin(s.Breath*MathF.PI*2f)+1f)*.5f*MathF.Pow(1f-Math.Clamp(s.RunSpeed,0,1),2f);Vector2 prev=headBlend;float prevRad=5f;var bv=new Vector2[16];
        for(int bi=0;bi<4;bi++)
        {
            int chunk=bi<2?1:2;Vector2 a=LBodyPos(c,s,bi);float r=LDisplayRad(c,s,chunk);if((bi&1)==0)r=(r+LDisplayRad(c,s,chunk-1))*.5f;float rr=r*(1f+breath*(3-bi)*.1f*(bi==0?.5f:1f))*s.Fatness;Vector2 d=LDir(a,prev),per=LPerpG(d);float dist=Vector2.Distance(a,prev);bv[bi*4]=a+d*dist-per*prevRad;bv[bi*4+1]=a+d*dist+per*prevRad;bv[bi*4+2]=a-per*rr;bv[bi*4+3]=a+per*rr;prevRad=rr;prev=a;
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",a,d,rr/10f,rr/10f,.5f,.5f,LizardU32(LBodyColor(c,s,black,bi/6f)));
        }
        uint bodyMeshCol=LizardU32(LBodyColor(c,s,black,.25f));
        for(int bi=0;bi<4;bi++){int k=bi*4;dl.AddTriangleFilled(DevWorldToScreen(bv[k],canvasMin),DevWorldToScreen(bv[k+1],canvasMin),DevWorldToScreen(bv[k+2],canvasMin),bodyMeshCol);dl.AddTriangleFilled(DevWorldToScreen(bv[k+1],canvasMin),DevWorldToScreen(bv[k+2],canvasMin),DevWorldToScreen(bv[k+3],canvasMin),bodyMeshCol);}

        // Tail MakeLongMesh topology from LizardGraphics.DrawSprites.
        if(s.Tail.Count>0)
        {
            var tv=new Vector2[s.Tail.Count*4];Vector2 last=c.Chunks[2].Pos;float rad=LDisplayRad(c,s,2)*s.Fatness;
            for(int i=0;i<s.Tail.Count;i++)
            {
                var ts=s.Tail[i];Vector2 d=LDir(last,ts.Pos),per=LPerpG(d);float overlap=Vector2.Distance(ts.Pos,last)/5f;float cr=((rad+ts.StretchedRad)*.5f)*s.Fatness*s.TailFatness;tv[i*4]=last-per*cr+d*overlap;tv[i*4+1]=last+per*cr+d*overlap;float tr=ts.StretchedRad*s.Fatness*s.TailFatness;if(i<s.Tail.Count-1){tv[i*4+2]=ts.Pos-per*tr-d*overlap;tv[i*4+3]=ts.Pos+per*tr-d*overlap;}else{tv[i*4+2]=ts.Pos;tv[i*4+3]=ts.Pos;}last=ts.Pos;rad=ts.StretchedRad*s.Fatness*s.TailFatness;
            }
            LDrawPointyLongMesh(dl,canvasMin,tv,i=>{float q=Math.Clamp(i/(float)Math.Max(1,(s.Tail.Count-1)*4),0,1);return LizardU32(LBodyColor(c,s,black,.5f+.5f*q));});
        }

        // Real LizardArm / LizardArmColor atlas elements.
        for(int i=0;i<s.Limbs.Count;i++)
        {
            var l=s.Limbs[i];float ts=Math.Clamp(creatureRuntime.RenderAlpha,0f,1f);Vector2 limbPos=Vector2.Lerp(l.LastPos,l.Pos,ts);Vector2 anchor=Vector2.Lerp(c.Chunks[l.AnchorChunk].LastPos,c.Chunks[l.AnchorChunk].Pos,ts);if(i<2){Vector2 mid=Vector2.Lerp(c.Chunks[1].LastPos,c.Chunks[1].Pos,ts);anchor=Vector2.Lerp(anchor,mid,.2f);}int val=Math.Clamp((int)(Vector2.Distance(limbPos,anchor)/(4f*p.LimbSize))+1,1,9);val+=9*(2-Math.Clamp((int)(MathF.Abs(l.Flip)*3f),0,2));if(i>=2)val+=27;string arm=val<10?$"LizardArm_0{val}":$"LizardArm_{val}",armC=val<10?$"LizardArmColor_0{val}":$"LizardArmColor_{val}";if(c.Template.Type=="EelLizard"&&i>=2)continue;Vector2 limbDir=LDir(anchor,limbPos);/* RW Custom.VecToDeg uses atan2(x,y): FSprite rotation=Aim(anchor,limb)-90 aligns the sprite's LOCAL X axis with anchor->limb. DrawVanillaAtlasSpriteRotated receives LOCAL Y as 'up', so up must be +90deg from limbDir. */Vector2 armUp=LPerpG(limbDir);float sy=(l.Flip>=0?1f:-1f)*p.LimbThickness;uint body=LizardU32(LBodyColor(c,s,black,.35f)),eff=LizardU32(s.EffectColor);DrawVanillaAtlasSpriteRotated(dl,canvasMin,arm,limbPos,armUp,p.LimbSize,sy,.5f,.5f,body);float alpha=(c.Template.Type is "WhiteLizard" or "CyanLizard" or "IndigoLizard")?MathF.Sin(s.CamoAmount*MathF.PI)*.3f:1f;Vector4 ec=s.EffectColor;ec.W*=alpha;DrawVanillaAtlasSpriteRotated(dl,canvasMin,armC,limbPos,armUp,p.LimbSize,sy,.5f,.5f,LizardU32(ec));
        }

        // Head: five genuine Futile elements with jaw split and head depth variant.
        Vector2 hp=Vector2.Lerp(s.Head,c.Chunks[0].Pos,.2f);Vector2 fwd=LDir(c.Chunks[0].Pos,s.Head),perp=LPerpG(fwd);float f=s.HeadDepthRotation;float jaw=Math.Clamp(s.JawOpen,0,1);float scale=p.HeadSize*s.IHeadSize;float sx=(f<0?-1f:1f)*scale;float lowerMove=jaw*f*p.JawOpenMoveJawsApart*p.JawOpenLowerJawFac,upperMove=jaw*f*p.JawOpenMoveJawsApart*(1-p.JawOpenLowerJawFac);float lowRot=-p.JawOpenAngle*p.JawOpenLowerJawFac*jaw*f,upRot=p.JawOpenAngle*(1-p.JawOpenLowerJawFac)*jaw*f;
        Vector2 lowPos=hp-perp*lowerMove,upPos=hp+perp*upperMove;Vector2 lowUp=LRotateG(fwd,lowRot),upperUp=LRotateG(fwd,upRot);Vector4 headC=LHeadColor(c,s,black);uint hc=LizardU32(headC),bc=LizardU32(black);uint lowerTeeth=bc,upperTeeth=bc,eye=bc,jawCol=hc,upperHeadCol=hc;
        if(c.Template.Type=="CyanLizard"){eye=LizardU32(s.EffectColor);lowerTeeth=upperTeeth=hc;jawCol=upperHeadCol=bc;}
        else if(c.Template.Type=="IndigoLizard"){Vector3 hsl=LRGB2HSL(s.EffectColor);eye=LizardU32(LHslG(hsl.X,hsl.Y,.7f));lowerTeeth=hc;upperTeeth=bc;jawCol=upperHeadCol=bc;}
        else if(c.Template.Type=="BlizzardLizard"){Vector4 white=new(.99f,1f,.98f,1f);eye=lowerTeeth=upperTeeth=LizardU32(white);}
        else if(c.Template.Type=="Salamander"&&s.BlackSalamander)eye=LizardU32(s.EffectColor);
        float baseAnchorY=c.Template.Type=="GreenLizard"?.55f:(c.Template.Type=="PeachLizard"?.8f:(c.Template.Type=="BlizzardLizard"?.55f:.7f));
        float A(int idx){int g=idx==3&&s.OverrideHeadGraphic>=0?s.OverrideHeadGraphic:p.HeadGraphics[idx];return g==9?.61f:(g==8?.65f:(idx==4&&g==3?.75f:baseAnchorY));}
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardJaw{hg}.{p.HeadGraphics[0]}",lowPos,lowUp,sx,scale,.5f,A(0),jawCol);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardLowerTeeth{hg}.{p.HeadGraphics[1]}",lowPos,lowUp,sx,scale,.5f,A(1),lowerTeeth);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardUpperTeeth{hg}.{p.HeadGraphics[2]}",upPos,upperUp,sx,scale,.5f,A(2),upperTeeth);
        DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardHead{hg}.{upperHead}",upPos,upperUp,sx,scale,.5f,A(3),upperHeadCol);
        if(c.Template.Type!="BlackLizard")DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardEyes{hg}.{p.HeadGraphics[4]}",upPos,upperUp,sx,scale,.5f,A(4),eye);

        DrawLizardTongue(dl,c,canvasMin,black);
        DrawLizardSpit(dl,c,canvasMin);
        DrawLizardCosmetics(dl,c,canvasMin,black,false);
        DrawLizardWatcherModules(dl,c,canvasMin);
        DrawLizardBubbleAndLightEffects(dl,c,canvasMin,black);
    }
    private static float LScurveG(float x,float k){x=x*2f-1f;if(x<0f){x=MathF.Abs(1f+x);return k*x/(k-x+1f)*.5f;}k=-1f-k;return .5f+k*x/(k-x+1f)*.5f;}
    private static Vector2 LRotateG(Vector2 v,float deg){float a=deg*MathF.PI/180f,co=MathF.Cos(a),si=MathF.Sin(a);return new(v.X*co-v.Y*si,v.X*si+v.Y*co);}
    private static Vector2 LNorm(Vector2 v){float l=v.Length();return l>.0001f?v/l:Vector2.UnitX;}
    private static float LSkinkStripeMask(float x,float y,Vector4 vertexColor)
    {
        // Futile/SkinkStripes.shader fragment math, CPU port for the standalone ImGui renderer.
        float random1=vertexColor.X*1000f-MathF.Floor(vertexColor.X*1000f);
        float random2=vertexColor.Y*1000f-MathF.Floor(vertexColor.Y*1000f);
        float random3=vertexColor.Z*1000f-MathF.Floor(vertexColor.Z*1000f);
        float dr=vertexColor.W*2f-1f,a=vertexColor.W;
        y+=MathF.Sin((x-dr*.5f)*30f+random1)*.005f*random3;
        float ss=(1f-MathF.Abs(MathF.Sin(y*(30f-random1*23f))))*1.5f-1f;
        float tt=MathF.Abs(MathF.Sin(y*(30f-random2*23f)))*2.75f-2f;
        if(x>a)x=-x+a*2f;
        ss=ss-x+a;ss=MathF.Floor(ss);ss=Math.Clamp(ss,0f,1f);
        tt=x+(tt-a+1f);tt=MathF.Floor(tt);tt=Math.Clamp(tt,0f,1f);
        return Math.Clamp(ss+tt,0f,1f);
    }

    private static (Vector2 pos,Vector2 dir,Vector2 perp,float rad) LSpine(RainWorldCreatureInstance c,RainWorldLizardRuntimeState s,float q)
    {
        q=Math.Clamp(q,0,1);var points=new List<Vector2>{Vector2.Lerp(LBodyPos(c,s,0),s.Head,.5f),LBodyPos(c,s,0),LBodyPos(c,s,1),LBodyPos(c,s,2),LBodyPos(c,s,3)};points.AddRange(s.Tail.Select(x=>x.Pos));if(points.Count<2)return(c.Center,Vector2.UnitX,Vector2.UnitY,5f);float f=q*(points.Count-1),ix=MathF.Floor(f),t=f-ix;int i=Math.Clamp((int)ix,0,points.Count-2);Vector2 a=points[i],b=points[i+1],pos=Vector2.Lerp(a,b,t),dir=LDir(a,b),per=LPerpG(dir);float rad=i<4?LDisplayRad(c,s,i<2?1:2)*s.Fatness:s.Tail[Math.Clamp(i-4,0,s.Tail.Count-1)].StretchedRad*s.Fatness*s.TailFatness;return(pos,dir,per,rad);
    }

    private static void LDrawCosmeticChain(ImDrawListPtr dl,Vector2 canvasMin,IReadOnlyList<Vector2> pts,Vector2 anchor,float width,uint color)
    {
        if(pts==null||pts.Count==0)return;Vector2 prev=anchor;float prevW=width;for(int i=0;i<pts.Count;i++){Vector2 cur=pts[i],d=LDir(prev,cur),per=LPerpG(d);float w=LMix(width,.25f,i/(float)Math.Max(1,pts.Count-1)),ov=Math.Min(3f,Vector2.Distance(prev,cur)*.2f);Vector2 a=prev-per*((prevW+w)*.5f)+d*ov,b=prev+per*((prevW+w)*.5f)+d*ov,cc=cur-per*w-d*ov,e=cur+per*w-d*ov;dl.AddTriangleFilled(DevWorldToScreen(a,canvasMin),DevWorldToScreen(b,canvasMin),DevWorldToScreen(cc,canvasMin),color);dl.AddTriangleFilled(DevWorldToScreen(b,canvasMin),DevWorldToScreen(cc,canvasMin),DevWorldToScreen(e,canvasMin),color);prev=cur;prevW=w;}
    }

    private static void DrawLizardCosmetics(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin,Vector4 black,bool behind)
    {
        var s=c.Lizard;if(s==null)return;int ordinal=0;foreach(var co in s.Cosmetics)
        {
            bool isBehind=co.Kind is RainWorldLizardCosmeticKind.TailFin or RainWorldLizardCosmeticKind.PeachBackFin or RainWorldLizardCosmeticKind.WingScales or RainWorldLizardCosmeticKind.TailGeckoScales or RainWorldLizardCosmeticKind.AxolotlGills or RainWorldLizardCosmeticKind.LongShoulderScales;if(isBehind!=behind){ordinal++;continue;}
            bool sourceLayout=co.ScalePositions.Count>0;int count=sourceLayout?co.ScalePositions.Count:Math.Max(1,co.Count);if(count==1&&!sourceLayout)count=co.Kind switch{RainWorldLizardCosmeticKind.SpineSpikes=>8,RainWorldLizardCosmeticKind.BumpHawk=>6,RainWorldLizardCosmeticKind.LongShoulderScales=>5,RainWorldLizardCosmeticKind.ShortBodyScales=>8,RainWorldLizardCosmeticKind.LongHeadScales=>4,RainWorldLizardCosmeticKind.TailTuft=>5,RainWorldLizardCosmeticKind.TailFin=>9,RainWorldLizardCosmeticKind.WingScales=>7,RainWorldLizardCosmeticKind.TailGeckoScales=>8,RainWorldLizardCosmeticKind.AxolotlGills=>6,RainWorldLizardCosmeticKind.Whiskers=>4,RainWorldLizardCosmeticKind.Antennae=>2,RainWorldLizardCosmeticKind.BodyStripes=>7,RainWorldLizardCosmeticKind.SkinkStripes=>7,RainWorldLizardCosmeticKind.SkinkSpeckles=>14,RainWorldLizardCosmeticKind.PeachHeadStripes=>1,RainWorldLizardCosmeticKind.PeachBackFin=>8,_=>1};
            for(int i=0;i<count;i++)
            {
                Vector2 layout=sourceLayout?co.ScalePositions[i]:Vector2.Zero;float norm=count<=1?0f:i/(float)(count-1);float q=sourceLayout?layout.Y:co.Kind switch{RainWorldLizardCosmeticKind.SpineSpikes or RainWorldLizardCosmeticKind.BumpHawk=>LMix(.05f,co.A,norm),RainWorldLizardCosmeticKind.TailFin=>LMix(1f-co.A,1f,norm),RainWorldLizardCosmeticKind.LongHeadScales or RainWorldLizardCosmeticKind.Antennae or RainWorldLizardCosmeticKind.Whiskers or RainWorldLizardCosmeticKind.PeachHeadStripes=>LMix(.02f,.2f,(i+1f)/(count+1f)),RainWorldLizardCosmeticKind.TailTuft or RainWorldLizardCosmeticKind.PeachBackFin or RainWorldLizardCosmeticKind.TailGeckoScales=>LMix(.58f,.98f,(i+1f)/(count+1f)),_=>LMix(.18f,.82f,(i+1f)/(count+1f))};var sp=LSpine(c,s,q);float lateral=sourceLayout?Math.Clamp(layout.X+s.DepthRotation,-1f,1f):(i%2==0?-0.7f:0.7f),side=MathF.Sign(Math.Abs(lateral)<.001f?(i%2==0?-1f:1f):lateral);Vector2 p=sp.pos+sp.perp*lateral*sp.rad;Vector2 outward=Vector2.Normalize(sp.perp*side+sp.dir*.15f);float sz=Math.Max(3f,sp.rad*.8f);uint ec=LizardU32(s.EffectColor),bc=LizardU32(black);
                switch(co.Kind)
                {
                    case RainWorldLizardCosmeticKind.SpineSpikes:
                    {
                        string a=$"LizardScaleA{co.Graphic}",b=$"LizardScaleB{co.Graphic}";float f=norm,size=LMix(co.B,co.C,MathF.Sin(MathF.Pow(f,Math.Max(.01f,co.Length))*MathF.PI)),depth=MathF.Abs(s.DepthRotation),sy=size*Math.Max(.2f,LInv(0f,.5f,depth)),sx=MathF.Sign(Math.Abs(s.DepthRotation)<.001f?1f:s.DepthRotation)*co.ScaleX*size;Vector2 outer=sp.pos+sp.perp*(Math.Clamp(s.DepthRotation,-1f,1f)*sp.rad);uint bodyC=LizardU32(LBodyColor(c,s,black,q));DrawVanillaAtlasSpriteRotated(dl,canvasMin,a,outer,sp.perp*MathF.Sign(s.DepthRotation==0?1:s.DepthRotation),sx,sy,.5f,.15f,bodyC);if(co.Colored){Vector4 cc=co.ColoredMode==2?LMixC(s.EffectColor,LBodyColor(c,s,black,q),MathF.Sqrt(f)):s.EffectColor;DrawVanillaAtlasSpriteRotated(dl,canvasMin,b,outer,sp.perp*MathF.Sign(s.DepthRotation==0?1:s.DepthRotation),sx,sy,.5f,.15f,LizardU32(cc));}break;
                    }
                    case RainWorldLizardCosmeticKind.BumpHawk:
                    {
                        float baseSin=MathF.Sin(MathF.Pow(norm,Math.Max(.01f,co.Length))*MathF.PI),mix=norm<.5f?.5f:0f,size=LMix(co.B,co.C,LMix(baseSin,1f,mix));Vector4 hc=co.Colored?LMixC(LHeadColor(c,s,black),LBodyColor(c,s,black,q),norm):LBodyColor(c,s,black,q);DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",sp.pos+sp.perp*(Math.Clamp(s.DepthRotation,-1f,1f)*sp.rad),outward,size,size,.5f,.5f,LizardU32(hc));break;
                    }
                    case RainWorldLizardCosmeticKind.LongShoulderScales:case RainWorldLizardCosmeticKind.LongHeadScales:{string a=$"LizardScaleA{co.Graphic}",b=$"LizardScaleB{co.Graphic}";uint baseCol=co.Kind==RainWorldLizardCosmeticKind.LongHeadScales?LizardU32(LHeadColor(c,s,black)):bc;DrawVanillaAtlasSpriteRotated(dl,canvasMin,a,p,outward,co.ScaleX*sz/10f,sz/5f,.5f,0f,baseCol);if(co.Colored)DrawVanillaAtlasSpriteRotated(dl,canvasMin,b,p,outward,co.ScaleX*sz/10f,sz/5f,.5f,0f,ec);break;}
                    case RainWorldLizardCosmeticKind.ShortBodyScales:DrawVanillaAtlasSpriteRotated(dl,canvasMin,"pixel",p,outward,1.5f,LMix(2f,5f,q),.5f,0f,ec);break;
                    case RainWorldLizardCosmeticKind.TailTuft:case RainWorldLizardCosmeticKind.TailFin:{string a=$"LizardScaleA{co.Graphic}",b=$"LizardScaleB{co.Graphic}";DrawVanillaAtlasSpriteRotated(dl,canvasMin,a,sp.pos,outward,co.ScaleX*sz/11f,sz/5f,.5f,.15f,bc);if(co.Colored)DrawVanillaAtlasSpriteRotated(dl,canvasMin,b,sp.pos,outward,co.ScaleX*sz/11f,sz/5f,.5f,.15f,ec);break;}
                    case RainWorldLizardCosmeticKind.PeachBackFin:{float f=norm,qf=.077f+co.Length*f;var ps=LSpine(c,s,qf);float size=LMix(co.B,co.C,MathF.Sin(MathF.Pow(f,Math.Max(.01f,co.A))*MathF.PI)),depth=MathF.Abs(s.DepthRotation),sy=size*Math.Max(.2f,LInv(0f,.5f,depth)),sx=MathF.Sign(Math.Abs(s.DepthRotation)<.001f?1f:s.DepthRotation)*co.ScaleX*size;Vector2 rd=LNorm(Vector2.Lerp(ps.perp*s.DepthRotation,ps.dir,f));DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardScaleA{co.Graphic}",ps.pos+ps.perp*(s.DepthRotation*ps.rad),rd,sx,sy,.5f,.15f,LizardU32(black));DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardScaleB{co.Graphic}",ps.pos+ps.perp*(s.DepthRotation*ps.rad),rd,sx,sy,.5f,.15f,ec);break;}
                    case RainWorldLizardCosmeticKind.WingScales:{int seg=Math.Max(2,co.Segments),sidei=i%2,val=(i/2)%seg,k=sidei*seg+val;if(k<co.Points.Count){float sq=.025f+(.025f+.15f*val)*co.C;var wsp=LSpine(c,s,sq);Vector2 anchor=wsp.pos+wsp.perp*(sidei==0?-1f:1f)*wsp.rad*(1f-MathF.Abs(s.DepthRotation)),tip=co.Points[k];uint wc=c.Template.Type=="ZoopLizard"?LizardU32(LBodyColor(c,s,black,sq)):bc;DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardScaleA{co.Graphic}",anchor,LDir(anchor,tip),1f,Math.Max(.05f,Vector2.Distance(anchor,tip)/20f),.5f,0f,wc);}break;}
                    case RainWorldLizardCosmeticKind.TailGeckoScales:DrawVanillaAtlasSpriteRotated(dl,canvasMin,i%3==0?"tinyStar":"Circle20",p,outward,sz/14f,sz/14f,.5f,.5f,ec);break;
                    case RainWorldLizardCosmeticKind.AxolotlGills:{string a=$"LizardScaleA{co.Graphic}",b=$"LizardScaleB{co.Graphic}";uint hc=LizardU32(LHeadColor(c,s,black));DrawVanillaAtlasSpriteRotated(dl,canvasMin,a,p,outward,sz/9f,sz/4f,.5f,0f,hc);if(co.Colored)DrawVanillaAtlasSpriteRotated(dl,canvasMin,b,p,outward,sz/9f,sz/4f,.5f,0f,ec);break;}
                    case RainWorldLizardCosmeticKind.Whiskers:{int seg=4,amt=Math.Max(3,co.Count),m=(i/2)%amt,sidei=i%2,start=(m*2+sidei)*seg;if(start+seg<=co.Points.Count){var chain=co.Points.Skip(start).Take(seg).ToArray();Vector2 hdir=LDir(c.Chunks[0].Pos,s.Head),hp=LPerpG(hdir);Vector2 anchor=s.Head+LDir(Vector2.Zero,hdir+hp*(sidei==0?-.3f:.3f))*(2.85f*s.IHeadSize);LDrawCosmeticChain(dl,canvasMin,chain,anchor,LMix(1.8f,.9f,m/(float)Math.Max(1,amt-1)),LizardU32(LHeadColor(c,s,black)));}break;}
                    case RainWorldLizardCosmeticKind.Antennae:{int seg=Math.Max(3,co.Segments),sidei=i%2,start=sidei*seg;if(start+seg<=co.Points.Count){var chain=co.Points.Skip(start).Take(seg).ToArray();Vector2 hdir=LDir(c.Chunks[0].Pos,s.Head),hp=LPerpG(hdir),adir=LDir(Vector2.Zero,hdir+hp*(sidei==0?-1.5f:1.5f));Vector2 anchor=s.Head+adir*(3f*s.IHeadSize);LDrawCosmeticChain(dl,canvasMin,chain,anchor,2.6f,LizardU32(LHeadColor(c,s,black)));uint antennaCol=LizardU32(LMixC(s.EffectColor,new Vector4(1f,.2f,.2f,1f),.75f));LDrawCosmeticChain(dl,canvasMin,chain,anchor,1.25f,antennaCol);}break;}
                    case RainWorldLizardCosmeticKind.BodyStripes:
                    {
                        // BodyStripes.DrawSprites(): each authored lateral root is a 4-vertex MakeLongMesh(1)
                        // reaching halfway to its paired root. Geometry is exact; ImGui cannot interpolate the
                        // two Futile vertex colours inside one triangle, so the half nearest the body uses BodyColor
                        // and the far half uses effectColor.
                        if(!sourceLayout||i>=co.ScalePositions.Count)break;int pair=(i%2==0?i+1:i-1);if(pair<0||pair>=co.ScalePositions.Count)break;
                        Vector2 l1=co.ScalePositions[i],l2=co.ScalePositions[pair];var aSp=LSpine(c,s,l1.Y);var bSp=LSpine(c,s,l2.Y);float da=Math.Clamp(l1.X+s.DepthRotation,-1f,1f),db=Math.Clamp(l2.X+s.DepthRotation,-1f,1f);Vector2 a0=aSp.pos+aSp.perp*(da*aSp.rad),b0=bSp.pos+bSp.perp*(db*bSp.rad);Vector2 d=LDir(a0,b0),per=LPerpG(d),mid=a0+d*(Vector2.Distance(a0,b0)*.5f);Vector2 v0=a0-per*.5f,v1=a0+per*.5f,v2=mid-per*3f,v3=mid+per*3f;uint body=LizardU32(LBodyColor(c,s,black,l1.Y));dl.AddTriangleFilled(DevWorldToScreen(v0,canvasMin),DevWorldToScreen(v1,canvasMin),DevWorldToScreen(v2,canvasMin),body);dl.AddTriangleFilled(DevWorldToScreen(v1,canvasMin),DevWorldToScreen(v2,canvasMin),DevWorldToScreen(v3,canvasMin),ec);break;
                    }
                    case RainWorldLizardCosmeticKind.SkinkStripes:
                    {
                        // Watcher.SkinkStripes.DrawSprites(): both meshes share the exact same spine vertices.
                        // The first mesh is BodyColor; the second executes Futile/SkinkStripes. The standalone
                        // renderer evaluates that fragment shader on a small CPU tessellation instead of drawing
                        // hand-authored lines, preserving its UV/depth/random stripe mask.
                        int seg=Math.Max(4,co.Segments);var left=new Vector2[seg];var right=new Vector2[seg];var depths=new float[seg];
                        for(int k=0;k<seg;k++){float stripeQ=k/(float)Math.Max(1,seg);var sd=LSpine(c,s,stripeQ);left[k]=sd.pos-sd.perp*sd.rad;right[k]=sd.pos+sd.perp*sd.rad;depths[k]=Math.Clamp(.5f+.5f*s.DepthRotation,-0f,1f);}
                        Vector4 stripeRgb=LMixC(s.EffectColor,black,.5f);const int crossSteps=10;const int longSteps=3;
                        for(int k=0;k<seg-1;k++)
                        {
                            float q0=k/(float)Math.Max(1,seg),q1=(k+1)/(float)Math.Max(1,seg);uint baseCol=LizardU32(LMixC(LBodyColor(c,s,black,q0),LBodyColor(c,s,black,q1),.5f));
                            dl.AddTriangleFilled(DevWorldToScreen(left[k],canvasMin),DevWorldToScreen(right[k],canvasMin),DevWorldToScreen(left[k+1],canvasMin),baseCol);dl.AddTriangleFilled(DevWorldToScreen(right[k],canvasMin),DevWorldToScreen(left[k+1],canvasMin),DevWorldToScreen(right[k+1],canvasMin),baseCol);
                            for(int yy=0;yy<longSteps;yy++)
                            {
                                float y0=(k+yy/(float)longSteps)/(float)Math.Max(1,seg-1),y1=(k+(yy+1f)/longSteps)/(float)Math.Max(1,seg-1),ym=(y0+y1)*.5f;float lt0=(yy)/(float)longSteps,lt1=(yy+1f)/longSteps,ltm=(lt0+lt1)*.5f;Vector2 l0=Vector2.Lerp(left[k],left[k+1],lt0),r0=Vector2.Lerp(right[k],right[k+1],lt0),l1=Vector2.Lerp(left[k],left[k+1],lt1),r1=Vector2.Lerp(right[k],right[k+1],lt1);float dep=LMix(depths[k],depths[k+1],ltm);Vector4 vc=new(stripeRgb.X,stripeRgb.Y,stripeRgb.Z,dep);
                                for(int xx=0;xx<crossSteps;xx++)
                                {
                                    float x0=xx/(float)crossSteps,x1=(xx+1f)/crossSteps,xm=(x0+x1)*.5f,mask=LSkinkStripeMask(xm,ym,vc);if(mask<=.001f)continue;Vector2 a0=Vector2.Lerp(l0,r0,x0),b0=Vector2.Lerp(l0,r0,x1),a1=Vector2.Lerp(l1,r1,x0),b1=Vector2.Lerp(l1,r1,x1);Vector4 sc=stripeRgb;sc.W=mask;uint su=LizardU32(sc);dl.AddTriangleFilled(DevWorldToScreen(a0,canvasMin),DevWorldToScreen(b0,canvasMin),DevWorldToScreen(a1,canvasMin),su);dl.AddTriangleFilled(DevWorldToScreen(b0,canvasMin),DevWorldToScreen(a1,canvasMin),DevWorldToScreen(b1,canvasMin),su);
                                }
                            }
                        }break;
                    }
                    case RainWorldLizardCosmeticKind.SkinkSpeckles:
                    {
                        if(i>=co.ScalePositions.Count||i>=co.ScaleLengths.Count)break;var info=co.ScalePositions[i];var sd=LSpine(c,s,info.X);float f=sd.dir.X*0f+s.DepthRotation+info.Y;if(f<-1f)f+=2f;else if(f>1f)f-=2f;Vector2 pp=sd.pos+sd.perp*(f*sd.rad*.9f);float sc=co.ScaleLengths[i]*(1f-MathF.Abs(f)*.3f)*sd.rad*.03f;DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",pp,outward,sc,sc,.5f,.5f,LizardU32(LBodyColor(c,s,black,info.X)));break;
                    }
                    case RainWorldLizardCosmeticKind.PeachHeadStripes:
                    {
                        int band=Math.Clamp(3-(int)(MathF.Abs(s.HeadDepthRotation)*3.9f),0,3);Vector2 hp=Vector2.Lerp(s.Head,c.Chunks[0].Pos,.2f),fwd=LDir(c.Chunks[0].Pos,s.Head),per=LPerpG(fwd);float f=s.HeadDepthRotation,jaw=Math.Clamp(s.JawOpen,0f,1f),scale=s.P.HeadSize*s.IHeadSize,sx=(MathF.Abs(f)<.00001f?0f:MathF.Sign(f))*scale;float upperMove=jaw*f*s.P.JawOpenMoveJawsApart*(1f-s.P.JawOpenLowerJawFac),upRot=s.P.JawOpenAngle*(1f-s.P.JawOpenLowerJawFac)*jaw*f;Vector2 upPos=hp+per*upperMove,upperUp=LRotateG(fwd,upRot);int uh=s.OverrideHeadGraphic>=0?s.OverrideHeadGraphic:s.P.HeadGraphics[3];float anchor=uh==9?.61f:(uh==8?.65f:.55f);float flicker=Math.Clamp(s.YellowCallCounter/20f,0f,1f);Vector4 red=s.EffectColor;red.Y*=.5f;red.Z*=.5f;red.X=LMix(red.X,1f,.75f);Vector4 pc=LMixC(red,Vector4.One,flicker);pc.W=Math.Clamp(co.A,0f,1f);if(flicker>.4f&&c.MainChunk.Submersion>.5f)pc=new Vector4(0f,1f/255f,0f,pc.W);DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"PeachLizardStripes{band}",upPos,upperUp,sx,scale,.5f,anchor,LizardU32(pc));break;
                    }
                    case RainWorldLizardCosmeticKind.JumpRings:
                    {
                        float t1=s.CyanJumpPrepare>0?.5f+.5f*LInv(Math.Max(1,s.CyanJumpPrepare),0f,s.CyanJumpCounter):1f;Vector4 ringCol=LHeadColor(c,s,black);if(s.CyanJumpPrepare>0)ringCol=LMixC(ringCol,LMixC(Vector4.One,s.EffectColor,t1),(float)((c.Seed+i*17)%100)/100f);
                        for(int ring=0;ring<2;ring++){var sd=LSpine(c,s,.06f+.12f*ring);Vector2 v=sd.dir;if(ring==0)v=LNorm(v-LDir(c.Chunks[0].Pos,s.Head));Vector2 pp=LPerpG(v);float rot=50f*LMix(s.HeadDepthRotation,s.DepthRotation,ring==0?.25f:.5f);for(int sidei=0;sidei<2;sidei++){Vector2 vec=LRotateG(Vector2.UnitX,rot+(sidei==0?-40f:40f));Vector2 p1=sd.pos+pp*(sd.rad*vec.X);Vector2 nd=ring==0?LNorm(v-LDir(p1,s.Head)*(2f*MathF.Abs(vec.Y))):LNorm(v+LDir(p1,s.Tail.Count>0?s.Tail[0].Pos:c.Chunks[2].Pos)*(2f*MathF.Abs(vec.Y)));Vector2 p2=sd.pos+pp*((sd.rad+2f*MathF.Pow(Math.Clamp(MathF.Abs(vec.X)*MathF.Abs(vec.Y),0f,1f),.5f))*vec.X)-nd*((1f-t1)*4f);float t2=MathF.Pow(Math.Clamp(MathF.Abs(vec.X),0f,1f),2f),sx0=vec.Y>0?LMix(.45f,0f,t2):0f,sx1=vec.Y>0?LMix(.27f,0f,t2)*t1:0f;DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",p1,nd,sx0,.55f,.5f,.5f,LizardU32(ringCol));DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Circle20",p2,nd,sx1,.33f*t1,.5f,.5f,LizardU32(black));}}break;
                    }
                    case RainWorldLizardCosmeticKind.SnowAccumulation:
                    {
                        if(i>=co.DebrisNames.Length||i>=co.DebrisSpinePos.Length||i>=co.DebrisAlpha.Length||co.DebrisAlpha[i]<=.001f)break;
                        float dq=co.DebrisSpinePos[i];var dsp=LSpine(c,s,dq);Vector2 v=dsp.dir;if(dq<.34f)v=LDir(Vector2.Zero,v-LDir(c.Chunks[0].Pos,s.Head));Vector2 dp=dsp.perp;float ang=50f*LMix(s.HeadDepthRotation,s.DepthRotation,.2f+dq)+(i<co.DebrisRotate.Length?co.DebrisRotate[i]:0f);Vector2 vec=LRotateG(Vector2.UnitX,ang);float n1=LMix(.9f,.3f,dq),n2=LMix(1.8f,.7f,dq);Vector2 pos=dsp.pos+dp*(dsp.rad*n2*vec.X),rotDir=dq<.34f?LDir(Vector2.Zero,v-LDir(pos,s.Head)*(2f*MathF.Abs(vec.Y))):LDir(Vector2.Zero,v+LDir(pos,s.Tail.Count>0?s.Tail[0].Pos:c.Chunks[2].Pos)*(2f*MathF.Abs(vec.Y)));float tx=MathF.Pow(Math.Clamp(MathF.Abs(vec.X),0f,1f),2f),scaleX=vec.Y>0?LMix(n1*.9f,0f,tx):0f,sat=co.Count>0?co.DebrisRevealed/(float)co.Count:0f;Vector4 snow=LMixC(Vector4.One,LMixC(Vector4.One,s.CamoColor,.3f),Math.Min(1f,sat*1.5f));snow.W=co.DebrisAlpha[i];DrawVanillaAtlasSpriteRotated(dl,canvasMin,co.DebrisNames[i],pos,rotDir,scaleX,n1*1.1f,.5f,.5f,LizardU32(snow));break;
                    }
                }
            }ordinal++;
        }
    }

    private static void DrawLizardTongue(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin,Vector4 black)
    {
        var s=c.Lizard;var t=s?.Tongue;if(t==null||!t.Out)return;
        int n=t.Segments.Length;if(n==0)return;var verts=new Vector2[n*4];var cols=new uint[n*4];Vector2 prev=s.Head;float prevRad=8f;
        for(int i=0;i<n;i++)
        {
            Vector2 cur=t.Segments[i],d=LDir(prev,cur),per=LPerpG(d);float overlap=Vector2.Distance(cur,prev)/5f,rad=i<t.SegmentRadii.Length?t.SegmentRadii[i]:1f;Vector2 seam=per*((prevRad+rad)*.5f);
            verts[i*4]=prev-seam+d*overlap;verts[i*4+1]=prev+seam+d*overlap;
            if(i<n-1){verts[i*4+2]=cur-per*rad-d*overlap;verts[i*4+3]=cur+per*rad-d*overlap;}else{verts[i*4+2]=cur;verts[i*4+3]=cur;}
            float q=i/(float)Math.Max(1,n-1);Vector4 col=black;if(c.Template.Type=="CyanLizard")col=LMixC(LHeadColor(c,s,black),black,q);else if(c.Template.Type=="IndigoLizard")col=LMixC(black,s.EffectColor,q);uint u=LizardU32(col);for(int j=0;j<4;j++)cols[i*4+j]=u;prev=cur;prevRad=rad;
        }
        LDrawPointyLongMesh(dl,canvasMin,verts,i=>cols[Math.Clamp(i,0,cols.Length-1)]);
        Vector2 graph=t.Pos,near=t.Segments[Math.Max(0,n-2)];uint tip=LizardU32(c.Template.Type=="IndigoLizard"?s.EffectColor:black);DrawVanillaAtlasSpriteRotated(dl,canvasMin,"pixel",graph,LDir(graph,near),c.Template.Type=="BlueLizard"?.2f:.25f,Math.Max(.05f,Vector2.Distance(graph,near)*.05f),.5f,.5f,tip);
    }

    private static void DrawLizardSpit(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c.Lizard;if(s==null)return;Vector4 fog,black;float dark;if(!TryGetCreatureRuntimePalette(out fog,out black,out dark))black=new(.04f,.04f,.04f,1f);
        foreach(var sp in s.Spits)
        {
            float mass=Math.Clamp(sp.MassLeft,0f,1f),step=Vector2.Distance(sp.LastPos,sp.Pos),t1=LInv(30f,6f,step);Vector2 slime0=sp.SlimeCount>0?sp.Slime[0,0]:sp.Pos;float t2=LInv(6f,30f,LMix(step,Vector2.Distance(sp.Pos,slime0),t1));Vector2 v=LSlerpDir(LDir(sp.LastPos,sp.Pos),LDir(sp.Pos,slime0),t1);
            uint blackU=LizardU32(black);Vector4 dotC=c.Template.Type=="RedLizard"?new Vector4(1,0,0,1):s.EffectColor;uint dotU=LizardU32(dotC);
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",sp.Pos,v,LMix(.4f,.2f,t2)*mass,LMix(.3f,.7f,t2)*mass,.5f,.5f,dotU);
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",sp.Pos,v,LMix(.6f,.4f,t2)*mass,LMix(.5f,1f,t2)*mass,.5f,.5f,blackU);
            for(int i=0;i<sp.SlimeCount;i++)
            {
                Vector2 p=sp.Slime[i,0];int par=(int)sp.Slime[i,3].X;Vector2 anchor=par>=0&&par<sp.SlimeCount?sp.Slime[par,0]:sp.Pos;float dist=Vector2.Distance(p,anchor);float ideal=sp.Slime[i,3].Y*3.5f;float width=LMix(6f,2f,MathF.Pow(Math.Clamp(dist/Math.Max(.001f,ideal),0f,1f),2f))*mass;dl.AddLine(DevWorldToScreen(p,canvasMin),DevWorldToScreen(anchor,canvasMin),blackU,Math.Max(.5f,width));
            }
        }
    }

    private static void DrawLizardSmokeEffects(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin,Vector4 black)
    {
        var s=c.Lizard;if(s==null||s.Smoke.Count==0)return;Vector4 fog,blk;float dark;if(!TryGetCreatureRuntimePalette(out fog,out blk,out dark))fog=new(.45f,.45f,.45f,1f);Vector4 fade=LMixC(black,fog,.6f);
        for(int i=0;i<s.Smoke.Count;i++)
        {
            var sm=s.Smoke[i];float life=Math.Clamp(sm.Life,0f,1f),stretch=Math.Clamp(sm.Stretched,0f,1f),age=1f-life;
            float baseRad=LMix(4f,sm.Rad,MathF.Pow(age,.2f)),r0=baseRad+stretch*(sm.Rad-4f),r1=1.5f*LMix(2f,sm.Rad,MathF.Pow(age,.2f));if(!sm.Big){r0*=.2f;r1*=.2f;}else{float g=1f+LInv(0f,10f,sm.Counter);r0*=g;r1*=g;}if(sm.Blizzard){r0*=2f;r1*=2f;}
            Vector4 col;if(sm.Blizzard&&sm.Shield)col=LMixC(fade,new Vector4(.95f,.95f,1f,1f),life);else if(sm.Blizzard)col=LMixC(new Vector4(.5f,.5f,.5f,1f),new Vector4(.7f,.7f,.9f,1f),sm.ColorLerp);else{Vector4 source=sm.Big?s.EffectColor:LHeadColor(c,s,black);col=LMixC(source,fade,(LInv(1f,.25f,life))*(sm.Big?1f:.5f));}float fadeAge=sm.Big?1f-.2f*LInv(0f,10f,sm.Counter):1f;
            float a0=MathF.Pow(life,.25f)*(1f-stretch)*fadeAge,a1=(.3f+MathF.Pow(MathF.Max(0f,MathF.Sin(life*MathF.PI)),.7f)*.65f*(1f-stretch))*fadeAge;if(sm.Blizzard&&sm.Shield)a0=LMix(a0,0f,.5f);
            Vector2 linger=sm.LingerPos;Vector2 d=LDir(sm.Pos,linger);float len=Vector2.Distance(sm.Pos,linger)+baseRad;Vector4 c0=col;c0.W*=a0;Vector4 c1=col;c1.W*=a1;
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",Vector2.Lerp(sm.Pos,linger,.5f),d,r0/16f,len/16f,.5f,.5f,LizardU32(c0));
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",sm.Pos,Vector2.UnitY,r1/16f,r1/16f,.5f,.5f,LizardU32(c1));
        }
    }

    private static void DrawLizardBubbleAndLightEffects(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin,Vector4 black)
    {
        var s=c.Lizard;if(s==null)return;float hrot=MathF.Atan2((s.Head-c.Chunks[0].Pos).Y,(s.Head-c.Chunks[0].Pos).X)*180f/MathF.PI;
        foreach(var b in s.Bubbles)
        {
            float life=Math.Clamp(b.Life,0f,1f),a=.625f*LMix(MathF.Sin(MathF.PI*life),life,.5f);int ix=0;if(b.Hollow){float den=Math.Max(.0001f,b.LifeWhenFree);float q=Math.Clamp((den-life)/den,0f,1f);ix=Math.Clamp((int)(MathF.Pow(q,b.HollowNess)*7f),1,7);}
            Vector4 col=LMixC(LHeadColor(c,s,black),black,1f-Math.Clamp(life*2f,0f,1f));Vector2 pos=b.Pos;
            if(b.StuckToOrigin||!b.FreeFloating)
            {
                Vector2 origin=b.StuckToOrigin?s.Head+LRotateG(b.OriginPoint,hrot):b.LiberatedOrigin;float dist=Vector2.Distance(pos,origin)/16f;float sx=Math.Min(a,a/Math.Max(.001f,LMix(dist,1f,.35f))),sy=Math.Max(a,dist-5f/16f),anchorY=LInv(1.25f,5f/16f,dist)*.5f;DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardBubble{ix}",pos,LDir(pos,origin),sx,sy,.5f,anchorY,LizardU32(col));
            }
            else DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"LizardBubble{ix}",pos,Vector2.UnitY,a,a,.5f,.5f,LizardU32(col));
        }
        foreach(var j in s.JumpLights)
        {
            float life=Math.Clamp(j.Life,0f,1f),p=Math.Clamp(j.Intensity,0f,1f);float size=LMix(20f+10f*p,40f+30f*p,life)+LMix(50f,90f,p)*MathF.Sin(life*life*MathF.PI);Vector4 ec=s.EffectColor;
            Vector4 c0=ec;c0.W*=MathF.Pow(LInv(0f,.5f,life),.5f);DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",j.Pos,Vector2.UnitY,size*2f/8f,size*2f/8f,.5f,.5f,LizardU32(c0));
            Vector4 c1=ec;c1.W*=life*life*(.4f+.4f*p);DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",j.Pos,Vector2.UnitY,size/8f,size/8f,.5f,.5f,LizardU32(c1));
            Vector4 c2=Vector4.One;c2.W*=MathF.Pow(LInv(.25f,1f,life),3f)*p;float rs=.6f;DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",j.Pos,Vector2.UnitY,size*rs/8f,size*rs/8f,.5f,.5f,LizardU32(c2));
        }
    }

    private static void DrawLizardWatcherModules(ImDrawListPtr dl,RainWorldCreatureInstance c,Vector2 canvasMin)
    {
        var s=c.Lizard;if(s==null)return;
        if(c.Template.Type=="BasiliskLizard"&&s.BasiliskField>.01f)
        {
            // Watcher.BasiliskSlowField is a Futile_White sprite driven by the Adrenaline shader.
            // The standalone ImGui overlay cannot execute that Unity shader; preserve its exact sprite
            // transform/encoded RGBA so a shader-backed creature pass can consume the same values.
            Vector2 nv=s.BasiliskSmoothedVel.LengthSquared()>.0001f?Vector2.Normalize(s.BasiliskSmoothedVel):Vector2.Zero;
            Vector4 enc=new(LInv(-1f,1f,nv.X),LInv(-1f,1f,-nv.Y),LInv(.2f,6f,s.BasiliskSmoothedVel.Length()),Math.Clamp(s.BasiliskField,0f,1f));
            float sc=LMix(110f,80f,Math.Clamp(s.BasiliskField,0f,1f))/4f;
            // Draw the actual Futile_White element rather than a hand-made circle. Without Adrenaline
            // this is intentionally only the source sprite, not a fabricated replacement effect.
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",c.MainChunk.Pos,Vector2.UnitY,sc,sc,.5f,.5f,LizardU32(enc));
        }
        if(c.Template.Type=="BlizzardLizard")
        {
            Vector4 fog,black;float dark;TryGetCreatureRuntimePalette(out fog,out black,out dark);
            // BlizzardHaloShine.DrawSprites: real BlizardHaloShine0..3 atlas element copied from the
            // upper-head sprite transform, with the exact heat colour curve.
            int haloDepth=3-(int)(MathF.Abs(s.HeadDepthRotation)*3.9f);haloDepth=Math.Clamp(haloDepth,0,3);
            float heat=s.BlizzardHaloHeat;Vector4 hot=LMixC(new Vector4(1f,.4f,0f,1f),Vector4.One,MathF.Abs(MathF.Sin(s.BlizzardHaloWibble*.07f))*.3f);Vector4 hc=LMixC(Vector4.One,LMixC(new Vector4(.9f,.05f,0f,1f),hot,heat-1f),heat);
            Vector2 hp=Vector2.Lerp(s.Head,c.Chunks[0].Pos,.2f),fwd=LDir(c.Chunks[0].Pos,s.Head),perp=LPerpG(fwd);float f=s.HeadDepthRotation,jaw=Math.Clamp(s.JawOpen,0,1),scale=s.P.HeadSize*s.IHeadSize,sx=(MathF.Abs(f)<.00001f?0f:MathF.Sign(f))*scale;float upperMove=jaw*f*s.P.JawOpenMoveJawsApart*(1-s.P.JawOpenLowerJawFac),upRot=s.P.JawOpenAngle*(1-s.P.JawOpenLowerJawFac)*jaw*f;Vector2 upPos=hp+perp*upperMove,upperUp=LRotateG(fwd,upRot);int upperHead=s.OverrideHeadGraphic>=0?s.OverrideHeadGraphic:s.P.HeadGraphics[3];float anchor=upperHead==9?.61f:(upperHead==8?.65f:.55f);
            DrawVanillaAtlasSpriteRotated(dl,canvasMin,$"BlizardHaloShine{haloDepth}",upPos,upperUp,sx,scale,.5f,anchor,LizardU32(hc));

            // Watcher.BlizzardBeam: three genuine pixel sprites, exact widths, alpha, palette and ray hit.
            if(s.BlizzardBeam>.01f)
            {
                Vector2 from=c.MainChunk.Pos,end=s.BlizzardBeamHitPos;if(end==Vector2.Zero)end=s.LookPos;Vector2 dir=LDir(from,end);float len=Vector2.Distance(from,end),num=s.BlizzardBeamSize;Vector4 a=new(.9f,.85f,1f,1f),outer=LMixC(a,fog,.5f),mid=LMixC(a,fog,.2f);outer.W=.5f;mid.W=.8f;
                DrawVanillaAtlasSpriteRotated(dl,canvasMin,"pixel",from,dir,40f+20f*num,len,.5f,0f,LizardU32(outer));
                DrawVanillaAtlasSpriteRotated(dl,canvasMin,"pixel",from,dir,25f-10f*num,len,.5f,0f,LizardU32(mid));
                DrawVanillaAtlasSpriteRotated(dl,canvasMin,"pixel",from,dir,5f+5f*num,len,.5f,0f,LizardU32(a));
            }
            // BlizzardSteam uses Futile_White + HeatDistortion in Unity. Preserve the exact source
            // sprite transform and alpha; shader semantics remain a renderer-boundary item, not fake art.
            if(!c.Dead)
            {
                float t=LInv(.15f,.8f,s.BlizzardHeatersHeat[2]),alpha=LScurveG(s.BlizzardHeatersHeat[2],1.5f);Vector4 steam=Vector4.One;steam.W=alpha;DrawVanillaAtlasSpriteRotated(dl,canvasMin,"Futile_White",c.MainChunk.Pos+new Vector2(0,40f*t),Vector2.UnitY,LMix(10f,15f,t),LMix(15f,30f,t),.5f,.5f,LizardU32(steam));
            }
        }
    }
}
