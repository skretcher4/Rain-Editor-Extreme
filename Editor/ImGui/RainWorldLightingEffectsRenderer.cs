using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// RoomCamera fullscreen effects port.
// Source authority: RoomCamera.ApplyPalette/DrawUpdate + Futile/Fog.shader + Futile/LightBloom.shader.
internal sealed class RainWorldLightingEffectsRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Vertex{public Vector2 Position,UV;public Vertex(float x,float y,float u,float v){Position=new(x,y);UV=new(u,v);}}
    [ComImport,Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] private interface ID3DBlob{[PreserveSig]IntPtr GetBufferPointer();[PreserveSig]UIntPtr GetBufferSize();}
    [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.StdCall)] private static extern int D3DCompile(IntPtr pSrcData,UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    private const string Hlsl=@"
cbuffer Params:register(b0)
{
    float amount; float mode; float rainTime; float waterLevel;
    float4 palFog; float4 palSky;
    float2 screenSize; float hasBackground; float _unused1;
    float4 spriteRect;
};
Texture2D MainTex:register(t0);
Texture2D LevelTex:register(t1);
Texture2D ShadowTex:register(t2);
Texture2D NoiseTex:register(t3);
Texture2D BackgroundTex:register(t4);
Texture2D TerrainMaskTex:register(t5);
SamplerState LinearSamp:register(s0);
SamplerState PointSamp:register(s1);
struct I{float2 p:POSITION;float2 uv:TEXCOORD0;};
struct O{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 scr:TEXCOORD1;};
O VSMain(I v){O o;o.p=float4(v.p,0,1);o.uv=v.uv;o.scr=float2(v.p.x*.5+.5,v.p.y*.5+.5);return o;}
float2 LevelCoord(float2 scr){return (scr-spriteRect.xy)/max(spriteRect.zw-spriteRect.xy,float2(.000001,.000001));}
float2 RtCoord(float2 scr){return float2(scr.x,1.0-scr.y);}
float levelDepth(float4 col){float dp=fmod(round(col.r*255.0)-1.0,30.0)/30.0;if(col.r==1.0&&col.g==1.0&&col.b==1.0)dp=1.0;return dp;}
float4 addTerrain(float4 col,float2 tc){
    float ld=fmod(fmod(round(col.r*255.0),90.0)-1.0,30.0);if(all(col.rgb==float3(1,1,1)))ld=30.0;
    float2 sp=lerp(spriteRect.xy,spriteRect.zw,tc);float4 t=TerrainMaskTex.Sample(PointSamp,RtCoord(sp));float td=round((2.0-t.r*3.0)*30.0);
    if(ld<=td)return col;return float4((clamp(td,0.0,29.0)+31.0+(t.g>.5?90.0:0.0))/255.0,0,0,1);
}
bool levelLit(float2 tc,float2 centerScr){
    // Exact Futile/LightBloom.shader:100-112 + _CreatureMask.cginc:1-5 semantics.
    // IMPORTANT: CreatureMask is NOT `(depth > 5) && grab == 0`.  The source is:
    //     (((red - 1) % 30) > 5) * tex2D(_PreLevelColorGrab, scrPos) == 0
    // Therefore depths 0..5 multiply the grab by zero and PASS automatically.  Only pixels
    // deeper than 5 consult the named pre-Level grab.  This is why the physical Layer-1
    // front face (RWLE/Drizzle layer0, encoded depth 0) can participate in LightBurn.
    float4 c=LevelTex.Sample(PointSamp,tc);
    c=addTerrain(c,tc);
    int red=(int)round(c.r*255.0);
    if(!(red>90&&red<255))return false;
    int depth=(red-1)%30;
    if(depth<=5)return true;

    // For depth > 5, reproduce the second half of _CreatureMask: the CENTER screen pixel
    // in LevelColor's named _PreLevelColorGrab must be exactly zero.  In vanilla that grab
    // contains everything rendered before LevelColor (Shadows, BackgroundShortcuts,
    // Background, Midground, Items).  RVE reconstructs the parts it owns from the optional
    // BackgroundTexture plus the synthetic Shadows surface.
    if(hasBackground>0.5)
    {
        float4 bg=BackgroundTex.Sample(LinearSamp,RtCoord(centerScr));
        if(any(bg!=float4(0,0,0,0)))return false;
    }

    // LightBloom passes the same center i.scrPos to CreatureMask for all four blur taps.
    // Do NOT normalize SunBlock's 1/255 red control fill to empty here: vanilla's equality
    // test sees it as non-zero for depth > 5.  Projector black holes can therefore reopen
    // those deeper samples exactly through the Shadows grab.
    float4 pre=ShadowTex.Sample(LinearSamp,RtCoord(centerScr));
    return all(pre==float4(0,0,0,0));
}
float ntex(float2 uv){return NoiseTex.Sample(LinearSamp,frac(uv)).r;}
float4 PSMain(O i):SV_Target
{
    float2 scr=i.scr;
    float2 rt=RtCoord(scr);
    float2 tc=LevelCoord(scr);
    float4 grab=MainTex.Sample(LinearSamp,rt);

    // Futile/LightBloom.shader. The source moves in LEVEL texture coordinates for the lit test,
    // but samples the Bloom GrabPass in SCREEN coordinates. Keep those coordinate spaces separate.
    if(mode==3.0)
    {
        float4 accum=float4(0,0,0,1);
        float div=0.0,coef=1.0,fI=0.0;
        const float blur=.0012;
        float horFac=screenSize.y/max(screenSize.x,1.0);
        [unroll] for(int j=0;j<4;j++)
        {
            fI+=1.0;coef*=.82;
            float2 t,s;
            t=float2(tc.x,tc.y+fI*blur);s=float2(scr.x,scr.y+fI*blur);if(levelLit(t,scr))accum+=MainTex.Sample(LinearSamp,RtCoord(s))*coef;
            t=float2(tc.x-fI*blur*horFac,tc.y);s=float2(scr.x-fI*blur*horFac,scr.y);if(levelLit(t,scr))accum+=MainTex.Sample(LinearSamp,RtCoord(s))*coef;
            t=float2(tc.x+fI*blur*horFac,tc.y);s=float2(scr.x+fI*blur*horFac,scr.y);if(levelLit(t,scr))accum+=MainTex.Sample(LinearSamp,RtCoord(s))*coef;
            t=float2(tc.x,tc.y-fI*blur);s=float2(scr.x,scr.y-fI*blur);if(levelLit(t,scr))accum+=MainTex.Sample(LinearSamp,RtCoord(s))*coef;
            div+=4.0*coef;
        }
        div*=.5;
        // Exact shader tail: texcol = grabCol + (texcol/div) * i.clr.w.
        // Do not overwrite alpha with grab.a: LightBloom starts texcol.a at 1 and the
        // source shader returns that accumulated alpha through normal SrcAlpha blending.
        float4 outCol=grab+(accum/max(div,.000001))*amount;

        // Source parity: LightBurn never uses Shadows as its COLOR source, but IsLevelLit includes
        // _CreatureMask.cginc, which samples LevelColor's named _PreLevelColorGrab as an occlusion mask.
        // So the bloom source remains the current framebuffer, while eligibility requires: Lit flag,
        // the literal CreatureMask multiply/equality rule (depths 0..5 pass; deeper pixels require an empty pre-Level GrabPass).
        return outCol;
    }

    // Futile/Fog.shader, line-for-line math with the original three coordinate domains:
    // i.scrPos for screen/water/GrabTexture, textCoord for LevelTex, i.uv for the second noise wave.
    if(mode==5.0)
    {
        float waterAmt=clamp((scr.y-((1.0-waterLevel)-.11))*3.0,0.0,1.0);
        float fog2=.5+.5*sin((ntex(float2(tc.x*.6+rainTime*.08,tc.y-rainTime*.01))+rainTime*.04+i.uv.x)*6.28);
        float fog1=.5+.5*sin((ntex(float2(tc.x*.44-rainTime*.113,tc.y*1.2-rainTime*.0032))+rainTime*.05+i.uv.y)*6.28);
        fog1=lerp(fog1,fog2,.5);

        float4 lv=LevelTex.Sample(PointSamp,tc);
        float dp=levelDepth(lv);
        if(dp>6.0/30.0)
        {
            // Fog.shader has NO GrabPass. `_GrabTexture` is the global GrabPass left by
            // LevelColor, i.e. the pre-Level Shadows/BackgroundShortcuts surface. Sampling the
            // already-coloured room here collapses almost every pixel to 6/30 and kills fog.
            float4 g=ShadowTex.Sample(LinearSamp,rt);
            if(g.r>1.0/255.0||g.g!=0.0||g.b!=0.0)dp=6.0/30.0;
        }

        if(dp>=.99999997)
        {
            fog2=.5+.5*sin((ntex(float2(i.uv.x*1.7+rainTime*.113,i.uv.y*2.82))+rainTime*.14-i.uv.x)*6.28);
            fog2*=clamp(1.0-distance(i.uv,float2(0,.9)),0.0,1.0);
            fog2=pow(fog2,.2);
            fog2*=waterAmt;
            fog2*=1.0-pow(fog1,1.5);
            fog2*=amount;
            if(fog2>.5)
            {
                float3 c=lerp(palSky.rgb,float3(1,1,1),fog2>.6?.25:.1);
                return float4(c,1);
            }
        }

        fog1=pow(fog1,3.0);
        fog1*=amount;
        fog1=pow(fog1,1.0+(1.0-pow(dp,.1))*30.0);
        fog1=max(0.0,fog1-(1.0-waterAmt));
        fog1=pow(fog1,.2);
        if(fog1>.1)
        {
            float3 c=lerp(palFog.rgb,palSky.rgb,.5+.5*dp);
            return float4(c,fog1>.5?.6:.2);
        }
        return float4(0,0,0,0);
    }

    // Futile/SkyBloom.shader:96-175, ported literally.  This is not a generic bloom:
    // it samples only the four DIAGONALS, only accepts RGB exactly equal to palette (0,7),
    // shrinks/expands the blur radius with the shader's screen-space amount field, and blends
    // each channel only when the reconstructed sky value is brighter than the current pixel.
    if(mode==2.0)
    {
        float localAmount=sqrt(clamp(1.0-distance(float2(.2,.2),scr),0.0,1.0));
        localAmount*=amount;
        float blur=.0018*localAmount;
        float horFac=screenSize.y/max(screenSize.x,1.0);
        float4 texcol=float4(0,0,0,1);
        float div=1.0,coef=1.0,fI=0.0;
        [unroll] for(int j=0;j<5;j++)
        {
            fI+=1.0;coef*=.62;
            float2 q;float4 g;
            q=float2(scr.x-fI*blur*horFac,scr.y+fI*blur);g=MainTex.Sample(LinearSamp,RtCoord(q));if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            q=float2(scr.x+fI*blur*horFac,scr.y+fI*blur);g=MainTex.Sample(LinearSamp,RtCoord(q));if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            q=float2(scr.x+fI*blur*horFac,scr.y-fI*blur);g=MainTex.Sample(LinearSamp,RtCoord(q));if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            q=float2(scr.x-fI*blur*horFac,scr.y-fI*blur);g=MainTex.Sample(LinearSamp,RtCoord(q));if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
        }
        float4 grabCol=grab;
        div*=.75;
        texcol=(grabCol+texcol)/max(div,.000001);
        if(texcol.r>grabCol.r)grabCol.r=lerp(grabCol.r,texcol.r,localAmount);
        if(texcol.g>grabCol.g)grabCol.g=lerp(grabCol.g,texcol.g,localAmount);
        if(texcol.b>grabCol.b)grabCol.b=lerp(grabCol.b,texcol.b,localAmount);
        return grabCol;
    }

    // Futile/LightAndSkyBloom.shader:98-229.  The sky half is the same exact-palette diagonal
    // sampler as SkyBloom; the light half is a second diagonal accumulator gated by the encoded
    // LevelTex Lit flag + the literal CreatureMask semantics. The per-camera TerrainMaskTex
    // is merged through the same AddTerrain rule as _TerrainMask.cginc.
    if(mode==4.0)
    {
        float localAmount=sqrt(clamp(1.0-distance(float2(.2,.2),scr),0.0,1.0));
        localAmount*=amount;
        const float skyBlur=.0018;
        const float litBlur=.0018;
        float horFac=screenSize.y/max(screenSize.x,1.0);
        float4 texcol=float4(0,0,0,1);
        float4 addCol=float4(0,0,0,0);
        float4 midCol=grab;
        float div=1.0,coef=1.0,coef2=1.0,fI=0.0;
        [unroll] for(int j=0;j<6;j++)
        {
            fI+=1.0;coef*=.62;
            float2 q,t;float4 g;

            q=float2(scr.x-fI*skyBlur*horFac,scr.y+fI*skyBlur);
            g=MainTex.Sample(LinearSamp,RtCoord(q));
            if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            t=float2(tc.x-fI*litBlur*horFac,tc.y-fI*litBlur);
            if(levelLit(t,scr))addCol+=float4(max(midCol.rgb,g.rgb),1)*coef2;

            q=float2(scr.x+fI*skyBlur*horFac,scr.y+fI*skyBlur);
            g=MainTex.Sample(LinearSamp,RtCoord(q));
            if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            t=float2(tc.x+fI*litBlur*horFac,tc.y-fI*litBlur);
            if(levelLit(t,scr))addCol+=float4(max(midCol.rgb,g.rgb),1)*coef2;

            q=float2(scr.x+fI*skyBlur*horFac,scr.y-fI*skyBlur);
            g=MainTex.Sample(LinearSamp,RtCoord(q));
            if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            t=float2(tc.x+fI*litBlur*horFac,tc.y+fI*litBlur);
            if(levelLit(t,scr))addCol+=float4(max(midCol.rgb,g.rgb),1)*coef2;

            q=float2(scr.x-fI*skyBlur*horFac,scr.y-fI*skyBlur);
            g=MainTex.Sample(LinearSamp,RtCoord(q));
            if(all(g.rgb==palSky.rgb)){texcol+=g*coef;div+=coef;}
            t=float2(tc.x-fI*litBlur*horFac,tc.y+fI*litBlur);
            if(levelLit(t,scr))addCol+=float4(max(midCol.rgb,g.rgb),1)*coef2;

            coef2*=.9;
        }

        float4 grabCol=grab;
        grabCol+=texcol*.5;
        div*=.75;
        texcol=(grabCol+texcol)/max(div,.000001);
        grabCol.rgb=max(grabCol.rgb,texcol.rgb);

        float threshold=lerp(.7,.35,localAmount);
        addCol.rgb=max(float3(0,0,0),addCol.rgb-threshold);
        addCol*=.5;
        if(addCol.r>grabCol.r)grabCol.r=lerp(grabCol.r,addCol.r,localAmount);
        if(addCol.g>grabCol.g)grabCol.g=lerp(grabCol.g,addCol.g,localAmount);
        if(addCol.b>grabCol.b)grabCol.b=lerp(grabCol.b,addCol.b,localAmount);

        // Source ends with smoothRippleClip(grabCol,i.scrPos).  The standalone RVE's Watcher
        // ripple mask is composed by its dedicated CosmeticRipple runtime and is not bound as a
        // global fullscreen keyword texture here, so no fake substitute is applied.
        return grabCol;
    }

    // Futile/LevelMelt2.shader. RoomCamera creates this in the Bloom container only when
    // VoidMelt survives the fullscreen-effect priority chain. It is a vertical multi-sample melt,
    // NOT a generic bloom and NOT the same pass as LevelMelt on the encoded LevelGraphic.
    if(mode==6.0)
    {
        float2 textCoord=floor(scr*screenSize)/max(screenSize,float2(1,1));
        textCoord=(textCoord-spriteRect.xy)/max(spriteRect.zw-spriteRect.xy,float2(.000001,.000001));
        float2 grabPos=scr;
        float effectCol=ntex(float2(textCoord.x,textCoord.y*.05+rainTime*.0123));
        effectCol=.5+.5*sin(effectCol*3.14*8+textCoord.y*36.231+rainTime*.63*8.12);
        // Normal non-VoidSea RoomCamera branch sets fullScreenEffect.color = black, so i.clr.x=0.
        grabPos.y-=lerp(-.01,.01,effectCol)*amount;
        grabPos.x=(floor(grabPos.x*1366.0)+.5)/1366.0;
        grabPos.y=(floor(grabPos.y*768.0)+.5)/768.0;
        float4 grabCol=MainTex.Sample(LinearSamp,RtCoord(grabPos));
        [unroll] for(int j=1;j<4;j++)
        {
            grabPos.y+=lerp(-.05,.05,effectCol*j)*amount*((j%2)==1?-1.0:1.0);
            grabPos.x=(floor(grabPos.x*1366.0)+.5)/1366.0;
            grabPos.y=(floor(grabPos.y*768.0)+.5)/768.0;
            grabCol+=lerp(grabCol,MainTex.Sample(LinearSamp,RtCoord(grabPos)),.5);
        }
        grabCol/=5.0;
        float4 effCol=float4(.529,.365,.184,1);
        float av=(abs(effCol.r-grabCol.r)+abs(effCol.g-grabCol.g)+abs(effCol.b-grabCol.b))/3.0;
        grabCol=lerp(grabCol,lerp(float4(0,0,0,1),effCol,pow(1.0-av,10.0)*2.0),max(0.0,amount-.65)/.35);
        return grabCol*lerp(1.0,4.0-av,((grabCol.r+grabCol.g+grabCol.b)/3.0)*pow(clamp((amount-.5)*3.5,0.0,1.0),3.0));
    }

    // Legacy generic Bloom only.  SkyBloom and SkyAndLightBloom are handled above by their
    // source shaders and no longer share this approximation.
    float3 sum=0;float div2=0;
    [unroll]for(int j=1;j<=6;j++)
    {
        float f=(float)j;float w=pow(.92,f);
        float2 ox=float2(f/max(screenSize.x,1.0),0),oy=float2(0,f/max(screenSize.y,1.0));
        float3 a=MainTex.Sample(LinearSamp,rt+ox).rgb,b=MainTex.Sample(LinearSamp,rt-ox).rgb,c=MainTex.Sample(LinearSamp,rt+oy).rgb,d=MainTex.Sample(LinearSamp,rt-oy).rgb;
        sum+=(a+b+c+d)*w;div2+=4*w;
    }
    float3 blur2=sum/max(.001,div2);float3 out2=max(grab.rgb,blur2)+pow(max(blur2,0),1.5)*amount;return float4(out2,grab.a);
}";

    private readonly GraphicsDevice gd;private readonly ResourceFactory f;private readonly Shader vs,ps;private readonly ResourceLayout layout;private readonly Pipeline pipeOverride,pipeAlpha;private readonly DeviceBuffer vb,ib,cb;private sealed class Binding:IDisposable{public Texture Input,Level,Shadows,Noise,Background,Terrain;public TextureView InputView,LevelView,ShadowView,NoiseView,BackgroundView,TerrainView;public ResourceSet Set;public void Dispose(){try{Set?.Dispose();}catch{}try{InputView?.Dispose();}catch{}try{LevelView?.Dispose();}catch{}try{ShadowView?.Dispose();}catch{}try{NoiseView?.Dispose();}catch{}try{BackgroundView?.Dispose();}catch{}try{TerrainView?.Dispose();}catch{}}}
    private readonly System.Collections.Generic.List<Binding> bindings=new();private readonly float[] parms=new float[20];
    private ResourceSet BindingFor(Texture input,Texture level,Texture shadows,Texture noise,Texture background,Texture terrain)
    {
        for(int i=0;i<bindings.Count;i++){var b=bindings[i];if(ReferenceEquals(b.Input,input)&&ReferenceEquals(b.Level,level)&&ReferenceEquals(b.Shadows,shadows)&&ReferenceEquals(b.Noise,noise)&&ReferenceEquals(b.Background,background)&&ReferenceEquals(b.Terrain,terrain))return b.Set;}
        var n=new Binding{Input=input,Level=level,Shadows=shadows,Noise=noise,Background=background,Terrain=terrain};n.InputView=f.CreateTextureView(input);n.LevelView=f.CreateTextureView(level);n.ShadowView=f.CreateTextureView(shadows);n.NoiseView=f.CreateTextureView(noise);n.BackgroundView=f.CreateTextureView(background);n.TerrainView=f.CreateTextureView(terrain);n.Set=f.CreateResourceSet(new ResourceSetDescription(layout,cb,n.InputView,n.LevelView,n.ShadowView,n.NoiseView,n.BackgroundView,n.TerrainView,gd.LinearSampler,gd.PointSampler));bindings.Add(n);return n.Set;
    }

    public RainWorldLightingEffectsRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;
        vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params",ResourceKind.UniformBuffer,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LevelTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("ShadowTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("BackgroundTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("TerrainMaskTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LinearSamp",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("PointSamp",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{BlendState=BlendStateDescription.SingleOverrideBlend,DepthStencilState=DepthStencilStateDescription.Disabled,RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{layout},ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),Outputs=output};
        pipeOverride=f.CreateGraphicsPipeline(ref pd);pd.BlendState=BlendStateDescription.SingleAlphaBlend;pipeAlpha=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));ib=f.CreateBuffer(new BufferDescription(12,BufferUsage.IndexBuffer));cb=f.CreateBuffer(new BufferDescription(80,BufferUsage.UniformBuffer));
        gd.UpdateBuffer(vb,0,new[]{new Vertex(-1,-1,0,0),new Vertex(-1,1,0,1),new Vertex(1,1,1,1),new Vertex(1,-1,1,0)});gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});
    }

    private static bool SelectEffect(out int m,out float a,out string name)
    {
        m=0;a=0;name="";IntegratedDevToolsState.EffectInstance e;
        // Exact RoomCamera.ApplyPalette priority:
        // SkyBloom -> SkyAndLightBloom -> (Lightning wins over LightBurn inside the shared branch)
        // -> Fog -> Bloom -> VoidMelt(LevelMelt2). BkgOnlyLightning never creates LightBloom.
        e=IntegratedDevToolsRuntime.GetEffect("SkyBloom");
        if(e!=null&&e.Amount>0){m=2;a=e.Amount;name="SkyBloom";}
        else if((e=IntegratedDevToolsRuntime.GetEffect("SkyAndLightBloom"))!=null&&e.Amount>0){m=4;a=e.Amount;name="SkyAndLightBloom";}
        else if((e=IntegratedDevToolsRuntime.GetEffect("Lightning"))!=null&&e.Amount>0){m=3;a=e.Amount;name="Lightning";}
        else if((e=IntegratedDevToolsRuntime.GetEffect("LightBurn"))!=null&&e.Amount>0){m=3;a=e.Amount;name="LightBurn";}
        else if((e=IntegratedDevToolsRuntime.GetEffect("Fog"))!=null&&e.Amount>0){m=5;a=e.Amount;name="Fog";}
        else if((e=IntegratedDevToolsRuntime.GetEffect("Bloom"))!=null&&e.Amount>0){m=1;a=e.Amount;name="Bloom";}
        else if((e=IntegratedDevToolsRuntime.GetEffect("VoidMelt"))!=null&&e.Amount>0){m=6;a=e.Amount;name="VoidMelt";}
        return m!=0;
    }

    public bool RenderForeground(CommandList cl,Texture input,Texture level,Texture shadows,Texture background,bool hasBackground,Texture noise,Texture terrainMask,byte[] palette,double runtimeTime,float waterLevel,float baseLight)
    {
        if(!SelectEffect(out int m,out float a,out string name)||m!=5)return false;
        return RenderMode(cl,input,level,shadows,background,hasBackground,noise,terrainMask,palette,runtimeTime,waterLevel,baseLight,m,a,name);
    }

    public bool RenderPostWater(CommandList cl,Texture input,Texture level,Texture shadows,Texture background,bool hasBackground,Texture noise,Texture terrainMask,byte[] palette,double runtimeTime,float waterLevel,float baseLight)
    {
        if(!SelectEffect(out int m,out float a,out string name)||m==5)return false;
        return RenderMode(cl,input,level,shadows,background,hasBackground,noise,terrainMask,palette,runtimeTime,waterLevel,baseLight,m,a,name);
    }

    private bool RenderMode(CommandList cl,Texture input,Texture level,Texture shadows,Texture background,bool hasBackground,Texture noise,Texture terrainMask,byte[] palette,double runtimeTime,float waterLevel,float baseLight,int m,float a,string name)
    {
        if(input==null||level==null||shadows==null||background==null||noise==null||terrainMask==null)return false;
        float authoredAmount=Math.Clamp(a,0,1);
        a=authoredAmount;
        // RoomCamera.cs:917-920. Lightning shares LightBloom's shader with LightBurn, but its
        // alpha is NOT the authored amount: InverseLerp(0,.2,amount) * InverseLerp(-.7,0,baseLight).
        // LightBurn/Bloom/Sky* use authored amount * the same base-light attenuation.
        float lightAtten=Math.Clamp((baseLight+0.7f)/0.7f,0f,1f);
        if(name.Equals("Lightning",StringComparison.OrdinalIgnoreCase))a=Math.Clamp(authoredAmount/.2f,0f,1f)*lightAtten;
        else if(m==1||m==2||m==3||m==4)a*=lightAtten;
        Vector4 fog=PalettePixel(palette,0,2),sky=PalettePixel(palette,0,7);
        Array.Clear(parms,0,parms.Length);
        parms[0]=a;parms[1]=m;parms[2]=(float)runtimeTime;parms[3]=waterLevel;
        parms[4]=fog.X;parms[5]=fog.Y;parms[6]=fog.Z;parms[7]=fog.W;
        parms[8]=sky.X;parms[9]=sky.Y;parms[10]=sky.Z;parms[11]=sky.W;
        // RoomCamera.cs:843-845 + SetUpFullScreenEffect(): LightBloom does NOT use the
        // 1400x800 encoded LevelTexture as its screen domain. `_screenSize` is the visible
        // Futile screen (normally 1366x768), while `_spriteRect` maps that visible screen
        // back into the 1400x800 LevelGraphic overscan. Using 1400x800 for both made
        // IsLevelLit() sample the wrong encoded pixels, so LightBurn looked like it affected
        // the wrong depth/surfaces. Keep this identical to RainWorldRuntimeRenderer.FillGlobals.
        float targetW=Math.Max(1u,input.Width),targetH=Math.Max(1u,input.Height);
        float sw=Math.Max(1f,targetW-34f);
        float sh=Math.Min(768f,Math.Max(1f,targetH-32f));
        float screenOriginX=(targetW-sw)*.5f;
        float screenOriginY=18f;
        parms[12]=sw;parms[13]=sh;
        // Optional BackgroundTexture occupancy is folded into LightBloom's equivalent named
        // _PreLevelColorGrab without changing LevelColor/Projector's Shadows texture.
        parms[14]=hasBackground?1f:0f;parms[15]=0f;
        // RoomCamera.cs:843 exact `_spriteRect` geometry for the canonical camera.
        // vector2 is CamPos + (17,18) - .02; LevelGraphic is 1400x800.
        parms[16]=(-screenOriginX-.48f)/sw;
        parms[17]=(-screenOriginY+.52f)/sh;
        parms[18]=(-screenOriginX-.48f+level.Width)/sw;
        parms[19]=(-screenOriginY+.52f+level.Height)/sh;
        gd.UpdateBuffer(cb,0,parms);
        var set=BindingFor(input,level,shadows,noise,background,terrainMask);
        // SkyBloom.shader, LightAndSkyBloom.shader, LightBloom.shader and Fog.shader all declare
        // Blend SrcAlpha OneMinusSrcAlpha.  Only the still-legacy generic Bloom path keeps override.
        cl.SetPipeline((m==2||m==3||m==4||m==5||m==6)?pipeAlpha:pipeOverride);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed(6,1,0,0,0);
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME",name,"RoomEffect","RoomCamera + source shader",$"0.3.314 source-pass parity; amount={a:0.###}; authored={authoredAmount:0.###}; mode={m}; stage={(m==5?"Foreground":"Bloom")}; grab={(m==5?"LevelColor-global PreLevel/ShadowTex":"own Bloom GrabPass/MainTex")}; blend={(m==1?"legacy override":"SrcAlpha OneMinusSrcAlpha")}");
        if(m==3)
            LightingDebugLog.ThrottleInterpolated("lightburn-source-parity",.75,"LIGHTBURN-SOURCE",$"authoredAmount={authoredAmount:0.###} effectiveAlpha={a:0.###} baseLight={baseLight:0.###} screen={sw:0.#}x{sh:0.#} spriteRect={parms[16]:0.####},{parms[17]:0.####},{parms[18]:0.####},{parms[19]:0.####} mask=encoded LevelTex Lit flag + literal CreatureMask: depth<=5 PASS, depth>5 requires centered PreLevelColorGrab==0; bkgOccupancy={(hasBackground?"separate _bkg.png":"none")}; grab=Bloom/MainTex source=RoomCamera.cs:843,845,919-920 + LevelColor.shader:40-41 + LightBloom.shader:100-177 + _CreatureMask.cginc:1-5");
        else if(m==2)
            LightingDebugLog.ThrottleInterpolated("skybloom-source-parity",.75,"SKYBLOOM-SOURCE",$"authoredAmount={authoredAmount:0.###} effectiveAlpha={a:0.###} baseLight={baseLight:0.###} rings=5 diagonals=4 coef=.62 blur=.0018*screenAmount sky=palette[0,7] exactRGB stage=Bloom source=SkyBloom.shader:96-175");
        else if(m==4)
            LightingDebugLog.ThrottleInterpolated("skyandlight-source-parity",.75,"SKYANDLIGHTBLOOM-SOURCE",$"authoredAmount={authoredAmount:0.###} effectiveAlpha={a:0.###} baseLight={baseLight:0.###} rings=6 diagonals=4 skyCoef=.62 lightCoef=.9 threshold=lerp(.7,.35,screenAmount) lit=LevelTex+literal CreatureMask stage=Bloom source=LightAndSkyBloom.shader:98-229");
        return true;
    }

    private static Vector4 PalettePixel(byte[] b,int x,int y){if(b==null||b.Length<32*8*4)return new Vector4(.45f,.45f,.45f,1);int i=(y*32+x)*4;return new Vector4(b[i+2]/255f,b[i+1]/255f,b[i]/255f,b[i+3]/255f);}
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }

    private static byte[] Compile(string source,string entry,string profile)

        => RexD3DShaderCache.GetOrCompile("RainWorldLightingEffectsRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));

    private static byte[] CompileUncached(string source,string entry,string profile){byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;try{int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_LightingEffects.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);if(hr<0||code==IntPtr.Zero){string msg="";if(err!=IntPtr.Zero){try{object eo=Marshal.GetObjectForIUnknown(err);var eb=(ID3DBlob)eo;int len=checked((int)eb.GetBufferSize().ToUInt64());if(len>0)msg=Marshal.PtrToStringAnsi(eb.GetBufferPointer(),len)??"";Marshal.ReleaseComObject(eo);}catch{}}throw new InvalidOperationException("D3DCompile Lighting effects failed 0x"+hr.ToString("X8")+" "+msg);}object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;try{int len=checked((int)blob.GetBufferSize().ToUInt64());byte[] r=new byte[len];Marshal.Copy(blob.GetBufferPointer(),r,0,len);return r;}finally{Marshal.ReleaseComObject(obj);}}finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}}
    public void Dispose(){foreach(var b in bindings)try{b.Dispose();}catch{}bindings.Clear();try{cb?.Dispose();}catch{}try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipeAlpha?.Dispose();}catch{}try{pipeOverride?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}}
}
