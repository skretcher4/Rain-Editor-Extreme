using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    internal static bool IsRainWorldExperimentalThemeActive =>
        string.Equals((prefs?.Theme ?? string.Empty).Trim(), "Rain World (Experimental)", StringComparison.OrdinalIgnoreCase);

    internal static bool RainWorldUiTrySprite(ImDrawListPtr dl,string name,Vector2 center,float maxW,float maxH,uint tint=0xFFFFFFFF)
    {
        try
        {
            if(creatureAtlasCache==null||renderer==null||core==null)return false;
            string root=core.ImGuiGetRainWorldRoot()??string.Empty;
            if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase))
            {DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
            if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)return false;
            if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding))
            {binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
            float sw=Math.Max(1f,e.SourceW),sh=Math.Max(1f,e.SourceH);
            float scale=Math.Min(maxW/sw,maxH/sh);if(!float.IsFinite(scale)||scale<=0f)scale=1f;
            float x0=-sw*.5f+e.RectX,y0=-sh*.5f+e.RectY;
            Vector2 a=center+new Vector2(x0*scale,y0*scale);
            Vector2 b=a+new Vector2(e.RectW*scale,e.RectH*scale);
            dl.AddImage(binding,a,b,new Vector2(e.U0,e.V1),new Vector2(e.U1,e.V0),tint);
            return true;
        }
        catch{return false;}
    }

    internal static bool RainWorldUiHasSprite(string name)
    {
        try
        {
            if(creatureAtlasCache==null||core==null)return false;
            string root=core.ImGuiGetRainWorldRoot()??string.Empty;
            if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase))
            {DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
            return creatureAtlasCache.TryGet(name,out var e)&&e?.Texture!=null;
        }
        catch{return false;}
    }

    // Places an atlas element inside an exact screen-space box representing the element's
    // untrimmed Futile source rectangle. This lets the experimental UI reproduce the flips used
    // by Menu.RoundedRect instead of approximating its corner sprites.
    internal static bool RainWorldUiTrySpriteRect(ImDrawListPtr dl,string name,Vector2 topLeft,Vector2 sourceSize,bool flipX,bool flipY,uint tint)
    {
        try
        {
            if(creatureAtlasCache==null||renderer==null||core==null)return false;
            string root=core.ImGuiGetRainWorldRoot()??string.Empty;
            if(!string.Equals(root,creatureAtlasRoot,StringComparison.OrdinalIgnoreCase))
            {DisposeCreatureAtlasBindings(false);creatureAtlasRoot=root;creatureAtlasCache.SetRoot(root);}
            if(!creatureAtlasCache.TryGet(name,out var e)||e?.Texture==null)return false;
            if(!creatureAtlasBindings.TryGetValue(e.Texture,out IntPtr binding))
            {binding=renderer.GetOrCreateImGuiBinding(gd.ResourceFactory,e.Texture);creatureAtlasBindings[e.Texture]=binding;}
            float sw=Math.Max(1f,e.SourceW),sh=Math.Max(1f,e.SourceH);
            float sx=sourceSize.X/sw,sy=sourceSize.Y/sh;
            float rx=flipX?sw-e.RectX-e.RectW:e.RectX;
            float ry=flipY?sh-e.RectY-e.RectH:e.RectY;
            Vector2 a=topLeft+new Vector2(rx*sx,ry*sy);
            Vector2 b=a+new Vector2(e.RectW*sx,e.RectH*sy);
            Vector2 uv0=new(flipX?e.U1:e.U0,flipY?e.V0:e.V1);
            Vector2 uv1=new(flipX?e.U0:e.U1,flipY?e.V1:e.V0);
            dl.AddImage(binding,a,b,uv0,uv1,tint);
            return true;
        }
        catch{return false;}
    }

    private static void SetupRainWorldExperimentalStyle()
    {
        ImGui.StyleColorsDark();
        var s=ImGui.GetStyle();
        // Rain World menu / Remix MixedUI geometry. The widgets below take over the detailed drawing.
        s.Alpha=1f;s.DisabledAlpha=.42f;
        s.WindowPadding=new Vector2(8,8);s.WindowRounding=7f;s.WindowBorderSize=1f;
        // Child/popup surfaces are painted by the Rain World layer itself. Keeping ImGui's own
        // border enabled here produced the most obvious "two themes glued together" seams.
        s.ChildRounding=7f;s.ChildBorderSize=0f;s.PopupRounding=7f;s.PopupBorderSize=0f;
        s.FramePadding=new Vector2(7,5);s.FrameRounding=7f;s.FrameBorderSize=0f;
        s.ItemSpacing=new Vector2(8,5);s.ItemInnerSpacing=new Vector2(6,5);
        s.ScrollbarSize=15f;s.ScrollbarRounding=7f;s.GrabMinSize=20f;s.GrabRounding=7f;
        s.TabRounding=7f;s.TabBorderSize=0f;
        Vector4 medium=new(.66384f,.64360f,.69640f,1f);
        Vector4 dark=new(.29440f,.27600f,.32400f,1f);
        Vector4 veryDark=new(.14720f,.13800f,.16200f,1f);
        Vector4 black=new(0,0,0,1),black75=new(0,0,0,.75f),white=new(1,1,1,1);
        s.Colors[(int)ImGuiCol.Text]=medium;s.Colors[(int)ImGuiCol.TextDisabled]=veryDark;
        s.Colors[(int)ImGuiCol.WindowBg]=new Vector4(.018f,.018f,.022f,1f);
        s.Colors[(int)ImGuiCol.ChildBg]=Vector4.Zero;s.Colors[(int)ImGuiCol.PopupBg]=new Vector4(0f,0f,0f,.88f);
        s.Colors[(int)ImGuiCol.Border]=dark;s.Colors[(int)ImGuiCol.BorderShadow]=Vector4.Zero;
        s.Colors[(int)ImGuiCol.FrameBg]=black75;s.Colors[(int)ImGuiCol.FrameBgHovered]=new Vector4(.04f,.04f,.05f,.90f);s.Colors[(int)ImGuiCol.FrameBgActive]=new Vector4(.07f,.07f,.08f,.95f);
        s.Colors[(int)ImGuiCol.TitleBg]=black;s.Colors[(int)ImGuiCol.TitleBgActive]=new Vector4(.03f,.03f,.04f,1f);s.Colors[(int)ImGuiCol.TitleBgCollapsed]=black;
        s.Colors[(int)ImGuiCol.MenuBarBg]=new Vector4(0,0,0,.92f);
        s.Colors[(int)ImGuiCol.ScrollbarBg]=new Vector4(0,0,0,.35f);s.Colors[(int)ImGuiCol.ScrollbarGrab]=dark;s.Colors[(int)ImGuiCol.ScrollbarGrabHovered]=medium;s.Colors[(int)ImGuiCol.ScrollbarGrabActive]=white;
        s.Colors[(int)ImGuiCol.CheckMark]=medium;s.Colors[(int)ImGuiCol.SliderGrab]=medium;s.Colors[(int)ImGuiCol.SliderGrabActive]=white;
        s.Colors[(int)ImGuiCol.Button]=black75;s.Colors[(int)ImGuiCol.ButtonHovered]=new Vector4(.03f,.03f,.035f,.9f);s.Colors[(int)ImGuiCol.ButtonActive]=new Vector4(.06f,.06f,.07f,.95f);
        // Rain World's list/menu focus is an edge/glow treatment rather than ImGui's square row fill.
        s.Colors[(int)ImGuiCol.Header]=Vector4.Zero;s.Colors[(int)ImGuiCol.HeaderHovered]=Vector4.Zero;s.Colors[(int)ImGuiCol.HeaderActive]=Vector4.Zero;
        s.Colors[(int)ImGuiCol.Separator]=dark;s.Colors[(int)ImGuiCol.SeparatorHovered]=medium;s.Colors[(int)ImGuiCol.SeparatorActive]=white;
        s.Colors[(int)ImGuiCol.ResizeGrip]=new Vector4(medium.X,medium.Y,medium.Z,.25f);s.Colors[(int)ImGuiCol.ResizeGripHovered]=new Vector4(medium.X,medium.Y,medium.Z,.65f);s.Colors[(int)ImGuiCol.ResizeGripActive]=white;
        s.Colors[(int)ImGuiCol.Tab]=new Vector4(0,0,0,.30f);s.Colors[(int)ImGuiCol.TabHovered]=new Vector4(0,0,0,.42f);s.Colors[(int)ImGuiCol.TabActive]=new Vector4(0,0,0,.52f);
        s.Colors[(int)ImGuiCol.TabUnfocused]=new Vector4(0,0,0,.22f);s.Colors[(int)ImGuiCol.TabUnfocusedActive]=new Vector4(0,0,0,.36f);
        s.Colors[(int)ImGuiCol.TableHeaderBg]=new Vector4(.06f,.055f,.065f,1f);s.Colors[(int)ImGuiCol.TableBorderStrong]=dark;s.Colors[(int)ImGuiCol.TableBorderLight]=veryDark;
        s.Colors[(int)ImGuiCol.TextSelectedBg]=new Vector4(medium.X,medium.Y,medium.Z,.35f);s.Colors[(int)ImGuiCol.NavHighlight]=medium;
    }
}

// Compatibility layer: normal themes pass straight through to ImGui.NET. Rain World mode keeps
// ImGui's input/layout/docking but paints the menu controls with Rain World's Menu/Remix behaviour.
internal static class RexImGui
{
    private sealed class Anim
    {
        public float Col,SizeBump,Extra,Flash,Sin,SymbolHalf;
        public bool WasHovered;
    }
    private static readonly Dictionary<uint,Anim> anims=new();
    private static readonly Vector4 Medium=new(.66384f,.64360f,.69640f,1f);
    private static readonly Vector4 Dark=new(.29440f,.27600f,.32400f,1f);
    private static readonly Vector4 VeryDark=new(.14720f,.13800f,.16200f,1f);
    private static bool RW=>Program.IsRainWorldExperimentalThemeActive;

    private static string Visible(string label){if(string.IsNullOrEmpty(label))return string.Empty;int p=label.IndexOf("##",StringComparison.Ordinal);return p<0?label:label[..p];}
    private static float LerpTick(float from,float to,float lerp,float tick)
    {float n=from+(to-from)*lerp;return n>=to?Math.Max(n-tick,to):Math.Min(n+tick,to);}
    private static Anim A(string id,bool hovered,bool active=false,bool toggled=false)
    {
        uint key=ImGuiNET.ImGui.GetID(id);if(!anims.TryGetValue(key,out var a)){a=new Anim();anims[key]=a;}
        float mul=Math.Clamp(ImGuiNET.ImGui.GetIO().DeltaTime*60f,.25f,4f);
        a.Flash=LerpTick(a.Flash,0,.03f*mul,.16666667f*mul);
        if(hovered)
        {
            a.SizeBump=LerpTick(a.SizeBump,1,.1f*mul,.1f*mul);a.Sin+=mul;
            if(!a.WasHovered)a.Flash=1f;
            a.Col=Math.Min(1f,a.Col+.1f*mul);a.Extra=Math.Min(1f,a.Extra+.1f*mul);
        }
        else
        {a.SizeBump=LerpTick(a.SizeBump,0,.1f*mul,.05f*mul);a.Col=Math.Max(0,a.Col-.0333333f*mul);a.Extra=0;}
        // ButtonBehavior.toggled is separate from hover/Selected: it keeps the bump, pins sin to
        // 7.5 and guarantees a 0.75 flash without artificially increasing col.
        if(toggled)
        {a.SizeBump=LerpTick(a.SizeBump,1,.1f*mul,.1f*mul);a.Sin=7.5f;a.Flash=Math.Max(a.Flash,.75f);a.Extra=Math.Min(1f,a.Extra+.1f*mul);}
        if(active)a.Extra=0;
        a.WasHovered=hovered;return a;
    }
    private static Vector4 Mix(Vector4 a,Vector4 b,float t)=>Vector4.Lerp(a,b,Math.Clamp(t,0,1));
    private static uint U(Vector4 c)
    {c.W*=Math.Clamp(ImGuiNET.ImGui.GetStyle().Alpha,0f,1f);return ImGuiNET.ImGui.ColorConvertFloat4ToU32(c);}
    private static Vector4 ControlColor(Anim a,bool disabled=false)
    {if(disabled)return VeryDark;return Mix(Medium,Vector4.One,Math.Max(a.Col,a.Flash));}
    private static bool StyleSignalsToggled()
    {
        // Existing editor code marks active toolbar/layer buttons with temporary Button/Border
        // colors. Rain World widgets do not consume ImGui's button fill, so translate those legacy
        // overrides into ButtonBehavior.toggled instead of leaking Discord/Purple-era colors.
        var st=ImGuiNET.ImGui.GetStyle();Vector4 c=st.Colors[(int)ImGuiCol.Button];
        if(st.FrameBorderSize>=1.5f)return true;
        if(c.Z>c.X+.12f&&c.Z>.44f)return true;
        // Old active neutral tab/layer shade used by the editor.
        if(Math.Abs(c.X-.2588f)<.035f&&Math.Abs(c.Y-.2745f)<.035f&&Math.Abs(c.Z-.3020f)<.040f)return true;
        return false;
    }
    private static void ExactRoundedFill(ImDrawListPtr dl,Vector2 mn,Vector2 mx,uint tint)
    {
        float w=mx.X-mn.X,h=mx.Y-mn.Y;
        if(w<14f||h<14f||!Program.RainWorldUiHasSprite("UIroundedCornerInside"))
        {dl.AddRectFilled(mn,mx,tint,7f);return;}
        // Matches Menu.RoundedRect's 7 px Futile corner footprint and pixel fill body.
        dl.AddRectFilled(new Vector2(mn.X+7f,mn.Y),new Vector2(mx.X-7f,mx.Y),tint);
        dl.AddRectFilled(new Vector2(mn.X,mn.Y+7f),new Vector2(mx.X,mx.Y-7f),tint);
        Vector2 sz=new(7f,7f);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCornerInside",mn,sz,false,false,tint);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCornerInside",new Vector2(mx.X-7f,mn.Y),sz,true,false,tint);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCornerInside",new Vector2(mn.X,mx.Y-7f),sz,false,true,tint);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCornerInside",mx-sz,sz,true,true,tint);
    }
    private static void ExactRoundedBorder(ImDrawListPtr dl,Vector2 mn,Vector2 mx,uint tint)
    {
        float w=mx.X-mn.X,h=mx.Y-mn.Y;
        if(w<14f||h<14f||!Program.RainWorldUiHasSprite("UIroundedCorner"))
        {dl.AddRect(mn,mx,tint,7f,ImDrawFlags.RoundCornersAll,2f);return;}
        // Rain World snaps these to floor + .41 and uses 2 px "pixel" side sprites.
        float x=MathF.Floor(mn.X)+.41f,y=MathF.Floor(mn.Y)+.41f;
        float r=MathF.Floor(mx.X)+.41f,b=MathF.Floor(mx.Y)+.41f;
        dl.AddLine(new Vector2(x+1f,y+7f),new Vector2(x+1f,b-7f),tint,2f);
        dl.AddLine(new Vector2(x+7f,y+1f),new Vector2(r-7f,y+1f),tint,2f);
        dl.AddLine(new Vector2(r-1f,y+7f),new Vector2(r-1f,b-7f),tint,2f);
        dl.AddLine(new Vector2(x+7f,b-1f),new Vector2(r-7f,b-1f),tint,2f);
        Vector2 sz=new(7f,7f);
        // Futile's original orientation: TL normal, TR X-flipped, BL Y-flipped, BR XY-flipped.
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCorner",new Vector2(x,y),sz,false,false,tint);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCorner",new Vector2(r-7f,y),sz,true,false,tint);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCorner",new Vector2(x,b-7f),sz,false,true,tint);
        Program.RainWorldUiTrySpriteRect(dl,"UIroundedCorner",new Vector2(r-7f,b-7f),sz,true,true,tint);
    }
    private static void RRect(ImDrawListPtr dl,Vector2 mn,Vector2 mx,Anim a,bool active,bool selected=false,Vector2? bumpScale=null,Vector2? selectBumpScale=null)
    {
        Vector2 baseMn=mn,baseMx=mx;
        Vector2 bs=bumpScale??new Vector2(10,6);
        float bump=(a.SizeBump+.5f*MathF.Sin(a.Extra*MathF.PI))*(active?0f:1f);
        Vector2 ex=bs*bump*.5f;mn-=ex;mx+=ex;

        // SimpleButton/CheckBox set the fill sprite color Black->White from flash only,
        // while fillAlpha itself follows col 0.3 -> 0.6.
        float fill=.3f+(.6f-.3f)*a.Col;
        float f=Math.Clamp(a.Flash,0f,1f);
        ExactRoundedFill(dl,mn,mx,U(new Vector4(f,f,f,fill)));
        Vector4 edge=ControlColor(a);
        ExactRoundedBorder(dl,mn,mx,U(edge));

        // The second unfilled RoundedRect is Rain World's pulsing selection outline.
        if(a.SizeBump>0.001f||selected)
        {
            float pulse=(.5f+.5f*MathF.Sin(a.Sin/30f*MathF.PI*2f))*Math.Max(a.SizeBump,selected?1f:0f);
            Vector2 ss=selectBumpScale??new Vector2(2f,-2f);
            Vector2 sex=ss*bump*.5f;
            Vector2 smn=baseMn-sex,smx=baseMx+sex;
            Vector4 sc=new(edge.X,edge.Y,edge.Z,Math.Clamp(pulse,selected ? .85f : 0f,1f));
            ExactRoundedBorder(dl,smn,smx,U(sc));
        }
    }
    private static void DecorateCurrentWindowSurface(bool brightEdge=false)
    {
        if(!RW)return;
        Vector2 mn=ImGuiNET.ImGui.GetWindowPos();Vector2 mx=mn+ImGuiNET.ImGui.GetWindowSize();
        // Window backgrounds/title text are emitted by ImGui during Begin(). Drawing a custom fill
        // after Begin would cover those commands. Let ImGui provide the black rounded fill and add
        // only Rain World's exact 2 px / UIroundedCorner edge here.
        ExactRoundedBorder(ImGuiNET.ImGui.GetWindowDrawList(),mn+new Vector2(.5f),mx-new Vector2(.5f),U(brightEdge?Medium:Dark));
    }

    private static void FrameOutlineRectOn(ImDrawListPtr dl,string id,Vector2 mn,Vector2 mx,bool selected=false)
    {
        if(!RW)return;bool h=ImGuiNET.ImGui.IsItemHovered();bool act=ImGuiNET.ImGui.IsItemActive();var a=A(id,h,act,selected);
        Vector2 ex=new(a.SizeBump*1.5f);ExactRoundedBorder(dl,mn-ex,mx+ex,U(ControlColor(a)));
    }
    private static void FrameOutlineRect(string id,Vector2 mn,Vector2 mx,bool selected=false)
    {if(RW)FrameOutlineRectOn(ImGuiNET.ImGui.GetWindowDrawList(),id,mn,mx,selected);}
    private static void FrameOutline(string id,bool selected=false)
    {if(RW)FrameOutlineRect(id,ImGuiNET.ImGui.GetItemRectMin(),ImGuiNET.ImGui.GetItemRectMax(),selected);}
    private static void FrameOutlineFrame(string id,float frameWidth,bool selected=false,float frameHeight=0f)
    {
        if(!RW)return;Vector2 mn=ImGuiNET.ImGui.GetItemRectMin();float h=frameHeight>0f?frameHeight:ImGuiNET.ImGui.GetFrameHeight();
        FrameOutlineRect(id,mn,new Vector2(mn.X+Math.Max(1f,frameWidth),mn.Y+h),selected);
    }

    internal static void DecorateLastButton(string id,Vector2 mn,Vector2 mx,bool selected=false)
    {
        if(!RW)return;
        bool hover=ImGuiNET.ImGui.IsItemHovered(),active=ImGuiNET.ImGui.IsItemActive();
        if(hover)ImGuiNET.ImGui.SetMouseCursor(ImGuiNET.ImGuiMouseCursor.Hand);
        var a=A(id,hover,active,selected);
        RRect(ImGuiNET.ImGui.GetWindowDrawList(),mn,mx,a,active,selected);
    }

    public static bool Button(string label)=>Button(label,Vector2.Zero);
    public static bool Button(string label,Vector2 size)
    {
        if(!RW){bool plainHit=ImGuiNET.ImGui.Button(label,size);if(ImGuiNET.ImGui.IsItemHovered())ImGuiNET.ImGui.SetMouseCursor(ImGuiNET.ImGuiMouseCursor.Hand);return plainHit;}
        Vector2 text=ImGuiNET.ImGui.CalcTextSize(Visible(label));var st=ImGuiNET.ImGui.GetStyle();
        float w=size.X==0?text.X+st.FramePadding.X*2:size.X<0?Math.Max(1,ImGuiNET.ImGui.GetContentRegionAvail().X+size.X):size.X;
        float h=size.Y==0?text.Y+st.FramePadding.Y*2:size.Y;
        bool toggled=StyleSignalsToggled();bool hit=ImGuiNET.ImGui.InvisibleButton(label,new Vector2(w,h));bool hover=ImGuiNET.ImGui.IsItemHovered();if(hover)ImGuiNET.ImGui.SetMouseCursor(ImGuiNET.ImGuiMouseCursor.Hand);bool active=ImGuiNET.ImGui.IsItemActive();var a=A(label,hover,active,toggled);Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),mx=ImGuiNET.ImGui.GetItemRectMax();var dl=ImGuiNET.ImGui.GetWindowDrawList();RRect(dl,mn,mx,a,active,toggled);
        string vis=Visible(label);if(vis.Length>0){Vector2 ts=ImGuiNET.ImGui.CalcTextSize(vis);Vector2 p=(mn+mx-ts)*.5f;dl.AddText(p,U(ControlColor(a)),vis);}return hit;
    }
    public static bool SmallButton(string label)
    {if(!RW)return ImGuiNET.ImGui.SmallButton(label);var st=ImGuiNET.ImGui.GetStyle();Vector2 t=ImGuiNET.ImGui.CalcTextSize(Visible(label));return Button(label,new Vector2(t.X+st.FramePadding.X*2,t.Y+2));}

    public static bool Checkbox(string label,ref bool v)
    {
        if(!RW){bool plainHit=ImGuiNET.ImGui.Checkbox(label,ref v);if(ImGuiNET.ImGui.IsItemHovered())ImGuiNET.ImGui.SetMouseCursor(ImGuiNET.ImGuiMouseCursor.Hand);return plainHit;}
        var st=ImGuiNET.ImGui.GetStyle();float box=24f;string vis=Visible(label);Vector2 ts=ImGuiNET.ImGui.CalcTextSize(vis);float h=Math.Max(box,ts.Y);float w=box+(vis.Length>0?st.ItemInnerSpacing.X+ts.X:0);
        bool hit=ImGuiNET.ImGui.InvisibleButton(label,new Vector2(w,h));if(hit)v=!v;bool hover=ImGuiNET.ImGui.IsItemHovered();if(hover)ImGuiNET.ImGui.SetMouseCursor(ImGuiNET.ImGuiMouseCursor.Hand);bool active=ImGuiNET.ImGui.IsItemActive();var a=A(label,hover,active);float mul=Math.Clamp(ImGuiNET.ImGui.GetIO().DeltaTime*60f,.25f,4f);a.SymbolHalf=hover?LerpTick(a.SymbolHalf,1,.07f*mul,.0166667f*mul):0;
        Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),sq0=mn+new Vector2(0,(h-box)*.5f),sq1=sq0+new Vector2(box);var dl=ImGuiNET.ImGui.GetWindowDrawList();RRect(dl,sq0,sq1,a,active,false,new Vector2(4,4));
        float pulse=(.5f-.5f*MathF.Sin(a.Sin/30f*MathF.PI*2f))*a.SizeBump;Vector4 icon=Mix(ControlColor(a),VeryDark,pulse);float alpha=v?1f:a.SymbolHalf*.25f;uint tint=U(new Vector4(icon.X,icon.Y,icon.Z,alpha));Vector2 center=(sq0+sq1)*.5f;
        if(!Program.RainWorldUiTrySprite(dl,"Menu_Symbol_CheckBox",center,20,20,tint)&&alpha>.01f){dl.AddLine(center+new Vector2(-6,0),center+new Vector2(-1,5),tint,2);dl.AddLine(center+new Vector2(-1,5),center+new Vector2(7,-6),tint,2);}
        if(vis.Length>0)dl.AddText(new Vector2(sq1.X+st.ItemInnerSpacing.X,mn.Y+(h-ts.Y)*.5f),U(ControlColor(a)),vis);return hit;
    }

    public static bool SliderInt(string label,ref int v,int min,int max,string format="%d",ImGuiSliderFlags flags=ImGuiSliderFlags.None)
    {
        if(!RW)return ImGuiNET.ImGui.SliderInt(label,ref v,min,max,format,flags);
        float fw=ImGuiNET.ImGui.CalcItemWidth();
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.FrameBg,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.FrameBgActive,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.SliderGrab,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.SliderGrabActive,Vector4.Zero);ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,0f);
        bool changed=ImGuiNET.ImGui.SliderInt(label,ref v,min,max,format,flags);
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(5);DrawSlider(label,max==min?0f:(v-min)/(float)(max-min),fw);return changed;
    }
    public static bool SliderFloat(string label,ref float v,float min,float max,string format="%.3f",ImGuiSliderFlags flags=ImGuiSliderFlags.None)
    {
        if(!RW)return ImGuiNET.ImGui.SliderFloat(label,ref v,min,max,format,flags);
        float fw=ImGuiNET.ImGui.CalcItemWidth();
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.FrameBg,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.FrameBgActive,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.SliderGrab,Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.SliderGrabActive,Vector4.Zero);ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,0f);
        bool changed=ImGuiNET.ImGui.SliderFloat(label,ref v,min,max,format,flags);
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(5);DrawSlider(label,max==min?0f:(v-min)/(max-min),fw);return changed;
    }
    private static void DrawSlider(string id,float t,float frameWidth)
    {
        Vector2 itemMn=ImGuiNET.ImGui.GetItemRectMin();float frameH=ImGuiNET.ImGui.GetFrameHeight();Vector2 mn=itemMn,mx=new(itemMn.X+Math.Max(20f,frameWidth),itemMn.Y+frameH);bool h=ImGuiNET.ImGui.IsItemHovered(),act=ImGuiNET.ImGui.IsItemActive();var a=A(id,h,act);var dl=ImGuiNET.ImGui.GetWindowDrawList();Vector4 c=ControlColor(a);float cy=(mn.Y+mx.Y)*.5f;
        // Menu.Slider: 2 px line with 6 px end caps.
        dl.AddLine(new Vector2(mn.X+3f,cy),new Vector2(mx.X-3f,cy),U(c),2f);
        dl.AddLine(new Vector2(mn.X+1f,cy-3f),new Vector2(mn.X+1f,cy+3f),U(c),2f);
        dl.AddLine(new Vector2(mx.X-1f,cy-3f),new Vector2(mx.X-1f,cy+3f),U(c),2f);
        float x=mn.X+10f+Math.Clamp(t,0,1)*Math.Max(1f,mx.X-mn.X-20f);Vector2 k0=new(x-10f,cy-15f),k1=new(x+10f,cy+15f);RRect(dl,k0,k1,a,act,false,new Vector2(10,6),new Vector2(2,-2));
    }

    public static bool BeginCombo(string label,string preview,ImGuiComboFlags flags=ImGuiComboFlags.None)
    {
        if(!RW)return ImGuiNET.ImGui.BeginCombo(label,preview,flags);
        float fw=ImGuiNET.ImGui.CalcItemWidth();ImDrawListPtr parentDl=ImGuiNET.ImGui.GetWindowDrawList();
        bool r=ImGuiNET.ImGui.BeginCombo(label,preview,flags|ImGuiComboFlags.NoArrowButton);
        Vector2 mn=ImGuiNET.ImGui.GetItemRectMin();float fh=ImGuiNET.ImGui.GetFrameHeight();Vector2 mx=new(mn.X+Math.Max(1f,fw),mn.Y+fh);
        FrameOutlineRectOn(parentDl,label,mn,mx,r);
        uint c=U(ControlColor(A(label+"##arrow",ImGuiNET.ImGui.IsItemHovered(),ImGuiNET.ImGui.IsItemActive(),r)));
        Vector2 ac=new(mx.X-12f,(mn.Y+mx.Y)*.5f);
        if(!Program.RainWorldUiTrySprite(parentDl,"Big_Menu_Arrow",ac,12,12,c))
        {parentDl.AddTriangleFilled(ac+new Vector2(-4,-2),ac+new Vector2(4,-2),ac+new Vector2(0,3),c);}
        // BeginCombo leaves the combo popup as the current window when open. Give that window the
        // same DyeableRect treatment as Rain World's OpComboBox list.
        if(r)DecorateCurrentWindowSurface(true);
        return r;
    }
    private static void DecorateSelectable(string label,bool selected)
    {
        if(!RW)return;bool hover=ImGuiNET.ImGui.IsItemHovered();if(!hover&&!selected)return;
        var a=A(label,hover,ImGuiNET.ImGui.IsItemActive(),selected);Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),mx=ImGuiNET.ImGui.GetItemRectMax();
        // OpComboBox/ListBox emphasis is mostly edge/glow, not another button. This prevents rows
        // from looking like square ImGui headers while keeping dense editor lists readable.
        Vector4 c=ControlColor(a);float al=selected?.85f:.62f;
        ExactRoundedBorder(ImGuiNET.ImGui.GetWindowDrawList(),mn+new Vector2(1f),mx-new Vector2(1f),U(new Vector4(c.X,c.Y,c.Z,al)));
    }
    public static bool Selectable(string label,bool selected=false,ImGuiSelectableFlags flags=ImGuiSelectableFlags.None,Vector2 size=default)
    {bool r=ImGuiNET.ImGui.Selectable(label,selected,flags,size);DecorateSelectable(label,selected);return r;}
    public static bool Selectable(string label,ref bool selected,ImGuiSelectableFlags flags=ImGuiSelectableFlags.None,Vector2 size=default)
    {bool r=ImGuiNET.ImGui.Selectable(label,ref selected,flags,size);DecorateSelectable(label,selected);return r;}

    public static bool InputTextWithHint(string label,string hint,ref string value,uint maxLength,ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.InputTextWithHint(label,hint,ref value,maxLength,flags);if(RW)FrameOutlineFrame(label,fw);return r;}
    public static bool InputTextMultiline(string label,ref string value,uint maxLength,Vector2 size,ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {
        float avail=RW?ImGuiNET.ImGui.GetContentRegionAvail().X:0f;bool r=ImGuiNET.ImGui.InputTextMultiline(label,ref value,maxLength,size,flags);
        if(RW){Vector2 mn=ImGuiNET.ImGui.GetItemRectMin();float w=size.X>0?size.X:size.X<0?Math.Max(1f,avail+size.X):ImGuiNET.ImGui.GetItemRectMax().X-mn.X;float h=size.Y>0?size.Y:ImGuiNET.ImGui.GetItemRectMax().Y-mn.Y;FrameOutlineRect(label,mn,new Vector2(mn.X+w,mn.Y+h));}
        return r;
    }

    public static bool InputText(string label,ref string value,uint maxLength,ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.InputText(label,ref value,maxLength,flags);if(RW)FrameOutlineFrame(label,fw);return r;}
    public static bool InputInt(string label,ref int v,int step=1,int stepFast=100,ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.InputInt(label,ref v,step,stepFast,flags);if(RW)FrameOutlineFrame(label,fw);return r;}
    public static bool DragFloat(string label,ref float v,float speed=1f,float min=0,float max=0,string format="%.3f",ImGuiSliderFlags flags=ImGuiSliderFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.DragFloat(label,ref v,speed,min,max,format,flags);if(RW)FrameOutlineFrame(label,fw);return r;}
    public static bool DragInt(string label,ref int v,float speed=1f,int min=0,int max=0,string format="%d",ImGuiSliderFlags flags=ImGuiSliderFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.DragInt(label,ref v,speed,min,max,format,flags);if(RW)FrameOutlineFrame(label,fw);return r;}

    public static bool InputFloat(string label,ref float v,float step=0f,float stepFast=0f,string format="%.3f",ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.InputFloat(label,ref v,step,stepFast,format,flags);if(RW)FrameOutlineFrame(label,fw);return r;}
    public static bool InputFloat2(string label,ref Vector2 v,string format="%.3f",ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.InputFloat2(label,ref v,format,flags);if(RW)FrameOutlineFrame(label,fw);return r;}
    public static bool InputDouble(string label,ref double v,double step=0.0,double stepFast=0.0,string format="%.6f",ImGuiInputTextFlags flags=ImGuiInputTextFlags.None)
    {float fw=RW?ImGuiNET.ImGui.CalcItemWidth():0f;bool r=ImGuiNET.ImGui.InputDouble(label,ref v,step,stepFast,format,flags);if(RW)FrameOutlineFrame(label,fw);return r;}

    public static bool ColorButton(string descId,Vector4 col,ImGuiColorEditFlags flags=ImGuiColorEditFlags.None,Vector2 size=default)
    {
        if(!RW)return ImGuiNET.ImGui.ColorButton(descId,col,flags,size);
        float side=ImGuiNET.ImGui.GetFrameHeight();Vector2 sz=new(size.X>0f?size.X:side,size.Y>0f?size.Y:side);
        bool hit=ImGuiNET.ImGui.InvisibleButton(descId,sz);bool hover=ImGuiNET.ImGui.IsItemHovered(),active=ImGuiNET.ImGui.IsItemActive();var a=A(descId,hover,active);
        Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),mx=ImGuiNET.ImGui.GetItemRectMax();var dl=ImGuiNET.ImGui.GetWindowDrawList();RRect(dl,mn,mx,a,active,false,new Vector2(4f,4f),new Vector2(-2f,-2f));
        Vector2 pad=new(4f);Vector4 c=col;if((flags&ImGuiColorEditFlags.NoAlpha)!=0)c.W=1f;dl.AddRectFilled(mn+pad,mx-pad,U(c),3f);return hit;
    }
    public static bool ColorPicker3(string label,ref Vector3 col,ImGuiColorEditFlags flags=ImGuiColorEditFlags.None)
    {bool r=ImGuiNET.ImGui.ColorPicker3(label,ref col,flags);if(RW)FrameOutline(label);return r;}
    public static bool ColorEdit3(string label,ref Vector3 col,ImGuiColorEditFlags flags=ImGuiColorEditFlags.None)
    {bool r=ImGuiNET.ImGui.ColorEdit3(label,ref col,flags);if(RW)FrameOutline(label);return r;}

    public static bool ImageButton(string strId,IntPtr textureId,Vector2 size)
    {
        if(!RW)return ImGuiNET.ImGui.ImageButton(strId,textureId,size);
        var st=ImGuiNET.ImGui.GetStyle();Vector2 total=size+st.FramePadding*2f;bool toggled=StyleSignalsToggled();
        bool hit=ImGuiNET.ImGui.InvisibleButton(strId,total);bool hover=ImGuiNET.ImGui.IsItemHovered(),active=ImGuiNET.ImGui.IsItemActive();var a=A(strId,hover,active,toggled);
        Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),mx=ImGuiNET.ImGui.GetItemRectMax();var dl=ImGuiNET.ImGui.GetWindowDrawList();RRect(dl,mn,mx,a,active,toggled,new Vector2(6f,6f),new Vector2(-2f,-2f));
        Vector2 imn=mn+st.FramePadding,imx=imn+size;dl.AddImage(textureId,imn,imx);return hit;
    }

    public static bool CollapsingHeader(string label,ImGuiTreeNodeFlags flags=ImGuiTreeNodeFlags.None)
    {bool r=ImGuiNET.ImGui.CollapsingHeader(label,flags);if(RW)FrameOutline(label,r);return r;}
    public static bool TreeNode(string label)
    {bool r=ImGuiNET.ImGui.TreeNode(label);if(RW)FrameOutline(label,r);return r;}
    public static bool BeginTabItem(string label)
    {bool r=ImGuiNET.ImGui.BeginTabItem(label);if(RW)FrameOutline(label,r);return r;}
    public static bool BeginMenu(string label,bool enabled=true)
    {
        if(!RW)return ImGuiNET.ImGui.BeginMenu(label,enabled);
        ImDrawListPtr parentDl=ImGuiNET.ImGui.GetWindowDrawList();bool r=ImGuiNET.ImGui.BeginMenu(label,enabled);
        if(ImGuiNET.ImGui.IsItemHovered()||r)FrameOutlineRectOn(parentDl,label,ImGuiNET.ImGui.GetItemRectMin(),ImGuiNET.ImGui.GetItemRectMax(),r);
        if(r)DecorateCurrentWindowSurface(true);return r;
    }

    public static void ProgressBar(float fraction,Vector2 sizeArg,string overlay=null)
    {
        if(!RW){ImGuiNET.ImGui.ProgressBar(fraction,sizeArg,overlay);return;}
        float h=sizeArg.Y<=0?Math.Max(24f,ImGuiNET.ImGui.GetFrameHeight()):sizeArg.Y;
        float w=sizeArg.X<0?Math.Max(1f,ImGuiNET.ImGui.GetContentRegionAvail().X+sizeArg.X):sizeArg.X;
        if(w<=0)w=ImGuiNET.ImGui.GetContentRegionAvail().X;
        string id="##rw_progress_"+ImGuiNET.ImGui.GetCursorPosY().ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
        ImGuiNET.ImGui.Dummy(new Vector2(w,h));
        Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),mx=ImGuiNET.ImGui.GetItemRectMax();var dl=ImGuiNET.ImGui.GetWindowDrawList();
        var a=A(id,false,false);ExactRoundedFill(dl,mn,mx,U(new Vector4(0,0,0,.55f)));ExactRoundedBorder(dl,mn,mx,U(Dark));
        float t=Math.Clamp(fraction,0f,1f);if(t>0f)
        {
            Vector2 fm=mn+new Vector2(4),fx=new Vector2(mn.X+4f+(mx.X-mn.X-8f)*t,mx.Y-4f);
            if(fx.X>fm.X)dl.AddRectFilled(fm,fx,U(new Vector4(Medium.X,Medium.Y,Medium.Z,.72f)),4f);
        }
        string text=overlay??$"{t*100f:0}%";Vector2 ts=ImGuiNET.ImGui.CalcTextSize(text);dl.AddText((mn+mx-ts)*.5f,U(Mix(Medium,Vector4.One,t)),text);
    }

    public static void Separator()
    {
        if(!RW){ImGuiNET.ImGui.Separator();return;}
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.Separator,Vector4.Zero);ImGuiNET.ImGui.Separator();ImGuiNET.ImGui.PopStyleColor();
        Vector2 mn=ImGuiNET.ImGui.GetItemRectMin(),mx=ImGuiNET.ImGui.GetItemRectMax();float y=MathF.Floor((mn.Y+mx.Y)*.5f)+.5f;
        var dl=ImGuiNET.ImGui.GetWindowDrawList();uint c=U(new Vector4(Dark.X,Dark.Y,Dark.Z,.82f));
        dl.AddLine(new Vector2(mn.X+7f,y),new Vector2(Math.Max(mn.X+7f,mx.X-7f),y),c,2f);
    }

    public static bool BeginChild(string id,Vector2 size,bool border=false,ImGuiWindowFlags flags=ImGuiWindowFlags.None)
    {
        if(!RW)return ImGuiNET.ImGui.BeginChild(id,size,border,flags);
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.ChildBg,border?new Vector4(0f,0f,0f,.26f):Vector4.Zero);ImGuiNET.ImGui.PushStyleColor(ImGuiCol.Border,Vector4.Zero);
        ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize,0f);
        bool r=ImGuiNET.ImGui.BeginChild(id,size,false,flags);
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(2);
        if(border)DecorateCurrentWindowSurface();
        return r;
    }

    private static bool BeginPopupCore(string id,ImGuiWindowFlags flags)
    {
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.PopupBg,new Vector4(0f,0f,0f,.88f));ImGuiNET.ImGui.PushStyleColor(ImGuiCol.Border,Vector4.Zero);
        ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize,0f);
        bool r=ImGuiNET.ImGui.BeginPopup(id,flags);
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(2);
        if(r)DecorateCurrentWindowSurface(true);return r;
    }
    public static bool BeginPopup(string id,ImGuiWindowFlags flags=ImGuiWindowFlags.None)
    {return !RW?ImGuiNET.ImGui.BeginPopup(id,flags):BeginPopupCore(id,flags);}
    public static bool BeginPopupContextItem(string id=null)
    {
        if(!RW)return ImGuiNET.ImGui.BeginPopupContextItem(id);
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.PopupBg,new Vector4(0f,0f,0f,.88f));ImGuiNET.ImGui.PushStyleColor(ImGuiCol.Border,Vector4.Zero);
        ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize,0f);bool r=ImGuiNET.ImGui.BeginPopupContextItem(id);
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(2);if(r)DecorateCurrentWindowSurface(true);return r;
    }
    public static bool BeginPopupModal(string name,ref bool open,ImGuiWindowFlags flags=ImGuiWindowFlags.None)
    {
        if(!RW)return ImGuiNET.ImGui.BeginPopupModal(name,ref open,flags);
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.PopupBg,new Vector4(0f,0f,0f,.92f));ImGuiNET.ImGui.PushStyleColor(ImGuiCol.Border,Vector4.Zero);
        ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize,0f);
        bool r=ImGuiNET.ImGui.BeginPopupModal(name,ref open,flags);
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(2);
        if(r)DecorateCurrentWindowSurface(true);return r;
    }
    public static void BeginTooltip()
    {
        if(!RW){ImGuiNET.ImGui.BeginTooltip();return;}
        ImGuiNET.ImGui.PushStyleColor(ImGuiCol.PopupBg,new Vector4(0f,0f,0f,.92f));ImGuiNET.ImGui.PushStyleColor(ImGuiCol.Border,Vector4.Zero);
        ImGuiNET.ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize,0f);ImGuiNET.ImGui.BeginTooltip();
        ImGuiNET.ImGui.PopStyleVar();ImGuiNET.ImGui.PopStyleColor(2);DecorateCurrentWindowSurface();
    }
    public static void SetTooltip(string text)
    {if(!RW){ImGuiNET.ImGui.SetTooltip(text);return;}BeginTooltip();ImGuiNET.ImGui.TextUnformatted(text??string.Empty);ImGuiNET.ImGui.EndTooltip();}

    public static bool MenuItem(string label)=>MenuItem(label,null,false,true);
    public static bool MenuItem(string label,string shortcut)=>MenuItem(label,shortcut,false,true);
    public static bool MenuItem(string label,string shortcut,bool selected)=>MenuItem(label,shortcut,selected,true);
    public static bool MenuItem(string label,string shortcut,bool selected,bool enabled)
    {bool r=ImGuiNET.ImGui.MenuItem(label,shortcut,selected,enabled);if(RW&&(ImGuiNET.ImGui.IsItemHovered()||selected))FrameOutline(label,selected);return r;}
    public static bool MenuItem(string label,string shortcut,ref bool selected,bool enabled=true)
    {bool r=ImGuiNET.ImGui.MenuItem(label,shortcut,ref selected,enabled);if(RW&&(ImGuiNET.ImGui.IsItemHovered()||selected))FrameOutline(label,selected);return r;}
}
