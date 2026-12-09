using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Source-faithful runtime port of the CURRENT Rain World 1.11.8 LevelHeat variant.
// RainWorld.cs does not register shaders/LevelHeat.shader here: it creates the named FShader
// "LevelHeat" from Shader.Find("Futile/LevelColor") with the local keyword "levelheat".
// Selection/order is owned by RainWorldRuntimeRenderer and mirrors RoomCamera:
// BrokenPalette -> LevelMelt(VoidMelt) -> LevelHeat(LevelColor+levelheat) -> LevelColor.
internal sealed class RainWorldHeatWaveRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public Vector2 Position,UV; public Vertex(float x,float y,float u,float v){Position=new(x,y);UV=new(u,v);} }

    [ComImport,Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] UIntPtr GetBufferSize(); }
    [DllImport("d3dcompiler_47.dll",CallingConvention=CallingConvention.StdCall)]
    private static extern int D3DCompile(IntPtr pSrcData,UIntPtr SrcDataSize,[MarshalAs(UnmanagedType.LPStr)]string pSourceName,IntPtr pDefines,IntPtr pInclude,[MarshalAs(UnmanagedType.LPStr)]string pEntrypoint,[MarshalAs(UnmanagedType.LPStr)]string pTarget,uint Flags1,uint Flags2,out IntPtr ppCode,out IntPtr ppErrorMsgs);

    // Port of shaders/LevelColor.shader with the `levelheat` local keyword. The only adaptations are
    // explicit resource bindings and the Veldrid fullscreen vertex/RenderTexture Y convention.
    private const string Hlsl=@"
cbuffer Params:register(b0)
{
    float _RAIN; float _light; float _fogAmount; float _waterLevel;
    float _Grime; float _SwarmRoom; float _WetTerrain; float _cloudsSpeed;
    float _darkness; float _contrast; float _saturation; float _hue;
    float _brightness; float _heatAlpha; float _rimFix; float _unused0;
    float4 _spriteRect;
    float4 _lightDirAndPixelSize;
    float4 _AboveCloudsAtmosphereColor;
    float4 _MainTexInfo; // xy = texel size, zw = dimensions
};
Texture2D _MainTex:register(t0);
Texture2D _PalTex:register(t1);
Texture2D _NoiseTex:register(t2);
Texture2D _GrabTexture:register(t3);
Texture2D _GameplayRippleMask:register(t4);
SamplerState _Point:register(s0);
SamplerState _Linear:register(s1);
struct I{float2 p:POSITION;float2 uv:TEXCOORD0;};
struct O{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float2 uv2:TEXCOORD1;};
O VSMain(I v){O o;o.p=float4(v.p,0,1);o.uv=v.uv;o.uv2=v.uv-_MainTexInfo.xy*.5*_rimFix;return o;}
float4 MainP(float2 uv){return _MainTex.Sample(_Point,uv);}
float4 Pal(float2 uv){return _PalTex.Sample(_Point,uv);}
float Noise(float2 uv){return _NoiseTex.Sample(_Linear,frac(uv)).r;}
// Render targets in RVE are sampled upside-down relative to the room's logical bottom-left screen UV.
float4 GrabLogical(float2 logicalUV){return _GrabTexture.Sample(_Linear,float2(logicalUV.x,1.0-logicalUV.y));}
float3 applyHue(float3 aColor,float aHue)
{
    float angle=radians(aHue);float3 k=float3(.57735,.57735,.57735);float c=cos(angle);
    return aColor*c+cross(k,aColor)*sin(angle)+k*dot(k,aColor)*(1-c);
}
float4 PSMain(O i):SV_Target
{
    float4 setColor=float4(0,0,0,1);bool checkMaskOut=false;bool sky=false;
    float originalRed=round(MainP(i.uv).x*255.0);
    float ugh=fmod(fmod(originalRed,90.0)-1.0,30.0)/300.0;
    float displace=Noise(float2(i.uv.x*1.5-ugh+_RAIN*.01,i.uv.y*.25-ugh+_RAIN*.05));
    displace=saturate((sin((displace+i.uv.x+i.uv.y+_RAIN*.1)*3.0*3.14)-.95)*20.0);

    // In source on D3D, UNITY_UV_STARTS_AT_TOP flips screenPos.y and every GrabPass read then uses
    // 1-screenPos.y. Algebraically that returns this unflipped logical spriteRect position. Keep it
    // logical here and let GrabLogical perform the Veldrid RT flip once.
    float2 screenPos=float2(lerp(_spriteRect.x,_spriteRect.z,i.uv.x),lerp(_spriteRect.y,_spriteRect.w,i.uv.y));
    if(_WetTerrain<.5 || 1.0-screenPos.y>_waterLevel)displace=0;

    float4 texcol=MainP(float2(i.uv2.x,i.uv2.y+displace*.001));
    int red=(int)round(texcol.x*255.0);int green=(int)round(texcol.y*255.0);float effectCol=0;float heatEffectCol=0;
    if(texcol.x==1.0&&texcol.y==1.0&&texcol.z==1.0)
    {
        setColor=Pal(float2(.5/32.0,7.5/8.0));if(_rimFix>.5)setColor=_AboveCloudsAtmosphereColor;checkMaskOut=true;sky=true;
    }
    else
    {
        float notFloorDark=1;if(green>=16){notFloorDark=0;green-=16;}if(green>=8){effectCol=100;green-=8;}else effectCol=green;
        float shadow=Noise(float2(i.uv.x*.5+_RAIN*.1*_cloudsSpeed-.003*fmod((float)red,30.0),1-i.uv.y*.5+_RAIN*.2*_cloudsSpeed-.003*fmod((float)red,30.0)));
        shadow=.5+sin(fmod(shadow+_RAIN*.1*_cloudsSpeed-i.uv.y,1.0)*3.14*2)*.5;
        shadow=saturate((shadow-.5)*6+.5-_light*4);
        if(red>90)red-=90;else shadow=1;
        int paletteColor=clamp((int)floor((red-1)/30.0),0,2);
        red=(int)fmod((float)red-1,30.0);

        if(shadow!=1&&red>=5)
        {
            // _Functions.cginc FixEdgeShadowStretch(screenPos,false): xy iLerp(0,.3), zw iLerp(0,.1).
            float4 shadowFix=float4(saturate(screenPos/.3),saturate(screenPos/.1));
            float2 gp=float2(screenPos.x+-_lightDirAndPixelSize.x*_lightDirAndPixelSize.z*(red-5)*shadowFix.x,
                             screenPos.y-_lightDirAndPixelSize.y*_lightDirAndPixelSize.w*(red-5)*shadowFix.y);
            gp=lerp(gp,((gp-float2(.5,.3))*(1+(red-5.0)/460.0))+float2(.5,.3),shadowFix.zw);
            float4 g=GrabLogical(gp);if(g.x!=0||g.y!=0||g.z!=0)shadow=1;
        }
        if(red>=5)
        {
            float4 g=GrabLogical(screenPos);if(g.x>1.0/255.0||g.y!=0||g.z!=0)red=5;
        }

        heatEffectCol=Noise(float2(i.uv.x,i.uv.y*.5-_RAIN*.123));
        heatEffectCol=.5+.5*sin(heatEffectCol*3.14*8+i.uv.y*36.231-_RAIN*2.63+(red/30.0)*8.12);
        heatEffectCol*=.5+.5*sin(Noise(float2((1-i.uv.x)*2,i.uv.y*.5-_RAIN*.1862))*3.14*8+i.uv.y*50.231-_RAIN*4.75442+(red/30.0)*8.12);
        heatEffectCol=pow(1-heatEffectCol,30);
        float4 heatTexCol=MainP(float2(i.uv.x,i.uv.y+lerp(-.01,.02,heatEffectCol)*_heatAlpha));
        // LevelColor.shader RIPPLE branch: gameplay ripple pixels keep the undistorted level sample.
        float gameplayRippleMask=_GameplayRippleMask.Sample(_Linear,float2(i.uv.x,1.0-i.uv.y)).r;
        heatTexCol=lerp(heatTexCol,texcol,step(.2,gameplayRippleMask));
        texcol=heatTexCol;
        red=(int)round(texcol.x*255.0);red=(int)fmod((float)red-1,30.0);
        heatEffectCol=1-abs(heatEffectCol-.5)*2;
        heatEffectCol=pow(max(0,heatEffectCol-(1-_heatAlpha)),lerp(10.0,1.0,_heatAlpha));

        setColor=lerp(Pal(float2((red*notFloorDark)/32.0,(paletteColor+3+.5)/8.0)),Pal(float2((red*notFloorDark)/32.0,(paletteColor+.5)/8.0)),shadow);

        float rbcol=sin((_RAIN+Noise(float2(i.uv.x*2,i.uv.y*2))*4+red/12.0)*3.14*2)*.5+.5;
        setColor=lerp(setColor,Pal(float2((5.5+rbcol*25)/32.0,6.5/8.0)),(green>=4?.2:0)*_Grime);
        if(effectCol==100)
        {
            float4 decalCol=MainP(float2((255.5-round(texcol.z*255.0))/1400.0,799.5/800.0));
            if(paletteColor==2)decalCol=lerp(decalCol,float4(1,1,1,1),.2-shadow*.1);
            decalCol=lerp(decalCol,Pal(float2(1.5/32.0,7.5/8.0)),red/60.0);
            setColor=lerp(lerp(setColor,decalCol,.7),setColor*decalCol*1.5,lerp(.9,.3+.4*shadow,saturate((red-3.5)*.3)));
        }
        else if(green>0&&green<3)
        {
            float4 a=lerp(Pal(float2(30.5/32.0,(5.5-(effectCol-1)*2)/8.0)),Pal(float2(31.5/32.0,(5.5-(effectCol-1)*2)/8.0)),shadow);
            float4 b=lerp(Pal(float2(30.5/32.0,(4.5-(effectCol-1)*2)/8.0)),Pal(float2(31.5/32.0,(4.5-(effectCol-1)*2)/8.0)),shadow);
            setColor=lerp(setColor,lerp(a,b,red/30.0),texcol.z);
        }
        else if(green==3)setColor=lerp(setColor,float4(1,1,1,1),texcol.z*_SwarmRoom);
        setColor=lerp(setColor,Pal(float2(1.5/32.0,7.5/8.0)),saturate(red*(red<10?lerp(notFloorDark,1,.5):1)*_fogAmount/30.0));
    }

    if(red>=5)checkMaskOut=true;
    if(checkMaskOut)
    {
        float4 g=GrabLogical(screenPos);
        if(g.x>1.0/255.0||g.y!=0||g.z!=0){setColor=g;red=5;heatEffectCol=0;}
    }
    if(!sky&&(green==0||green>=3))
    {
        heatEffectCol=lerp(heatEffectCol,1,(red/30.0)*.1*_heatAlpha);
        float4 e0=Pal(float2(31.5/32.0,5.5/8.0)),e1=Pal(float2(30.5/32.0,4.5/8.0));
        if(heatEffectCol<.75)setColor=lerp(setColor,lerp(e0,e1,red/30.0),heatEffectCol/.75);
        else setColor=lerp(lerp(e0,e1,red/30.0),float4(1,1,1,1),heatEffectCol-.75);
    }

    setColor.rgb*=_darkness;
    setColor.rgb=((setColor.rgb-.5)*_contrast)+.5;
    float grey=dot(setColor.rgb,float3(.222,.707,.071));
    setColor.rgb=lerp(grey.xxx,setColor.rgb,_saturation);
    setColor.rgb=applyHue(setColor.rgb,_hue);
    setColor.rgb+=_brightness;
    return setColor;
}";

    private readonly GraphicsDevice gd; private readonly ResourceFactory f;
    private readonly Shader vs,ps; private readonly ResourceLayout layout; private readonly Pipeline pipe;
    private readonly DeviceBuffer vb,ib,cb; private readonly float[] p=new float[32];
    private TextureView neutralMaskView; private Texture neutralMaskTexture;
    private sealed class Binding : IDisposable
    {
        public Texture Main,Palette,Noise,Grab; public TextureView Mask;
        public TextureView MainView,PalView,NoiseView,GrabView; public ResourceSet Set;
        public void Dispose(){try{Set?.Dispose();}catch{}try{MainView?.Dispose();}catch{}try{PalView?.Dispose();}catch{}try{NoiseView?.Dispose();}catch{}try{GrabView?.Dispose();}catch{}}
    }
    private readonly System.Collections.Generic.List<Binding> bindings=new();
    private ResourceSet BindingFor(Texture main,Texture palette,Texture noise,Texture grab,TextureView mask)
    {
        for(int i=0;i<bindings.Count;i++){var b=bindings[i];if(ReferenceEquals(b.Main,main)&&ReferenceEquals(b.Palette,palette)&&ReferenceEquals(b.Noise,noise)&&ReferenceEquals(b.Grab,grab)&&ReferenceEquals(b.Mask,mask))return b.Set;}
        var n=new Binding{Main=main,Palette=palette,Noise=noise,Grab=grab,Mask=mask};
        n.MainView=f.CreateTextureView(main);n.PalView=f.CreateTextureView(palette);n.NoiseView=f.CreateTextureView(noise);n.GrabView=f.CreateTextureView(grab);
        n.Set=f.CreateResourceSet(new ResourceSetDescription(layout,cb,n.MainView,n.PalView,n.NoiseView,n.GrabView,mask,gd.PointSampler,gd.LinearSampler));bindings.Add(n);return n.Set;
    }

    public RainWorldHeatWaveRenderer(GraphicsDevice device,OutputDescription output)
    {
        gd=device;f=gd.ResourceFactory;
        vs=f.CreateShader(new ShaderDescription(ShaderStages.Vertex,Compile(Hlsl,"VSMain","vs_5_0"),"VSMain"));
        ps=f.CreateShader(new ShaderDescription(ShaderStages.Fragment,Compile(Hlsl,"PSMain","ps_5_0"),"PSMain"));
        layout=f.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params",ResourceKind.UniformBuffer,ShaderStages.Vertex|ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_MainTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_PalTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_NoiseTex",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GrabTexture",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_GameplayRippleMask",ResourceKind.TextureReadOnly,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Point",ResourceKind.Sampler,ShaderStages.Fragment),
            new ResourceLayoutElementDescription("_Linear",ResourceKind.Sampler,ShaderStages.Fragment)));
        var vl=new VertexLayoutDescription(
            new VertexElementDescription("POSITION",VertexElementSemantic.Position,VertexElementFormat.Float2),
            new VertexElementDescription("TEXCOORD",VertexElementSemantic.TextureCoordinate,VertexElementFormat.Float2));
        var pd=new GraphicsPipelineDescription{
            BlendState=BlendStateDescription.SingleAlphaBlend,
            DepthStencilState=DepthStencilStateDescription.Disabled,
            RasterizerState=new RasterizerStateDescription(FaceCullMode.None,PolygonFillMode.Solid,FrontFace.Clockwise,true,false),
            PrimitiveTopology=PrimitiveTopology.TriangleList,ResourceLayouts=new[]{layout},
            ShaderSet=new ShaderSetDescription(new[]{vl},new[]{vs,ps}),Outputs=output};
        pipe=f.CreateGraphicsPipeline(ref pd);
        vb=f.CreateBuffer(new BufferDescription((uint)(4*Marshal.SizeOf<Vertex>()),BufferUsage.VertexBuffer));
        ib=f.CreateBuffer(new BufferDescription(12,BufferUsage.IndexBuffer));
        cb=f.CreateBuffer(new BufferDescription(128,BufferUsage.UniformBuffer|BufferUsage.Dynamic));
        gd.UpdateBuffer(vb,0,new[]{new Vertex(-1,-1,0,0),new Vertex(-1,1,0,1),new Vertex(1,1,1,1),new Vertex(1,-1,1,0)});
        gd.UpdateBuffer(ib,0,new ushort[]{0,1,2,0,2,3});
        // LevelColor(levelheat) expects a black GameplayRippleGrab when the global RIPPLE
        // feature is absent. Never substitute the live GrabPass here: any non-black room
        // pixel would otherwise incorrectly suppress heat distortion.
        neutralMaskTexture=f.CreateTexture(TextureDescription.Texture2D(1,1,1,1,PixelFormat.R8_G8_B8_A8_UNorm,TextureUsage.Sampled));
        gd.UpdateTexture(neutralMaskTexture,new byte[]{0,0,0,0},0,0,0,1,1,1,0,0);
        neutralMaskView=f.CreateTextureView(neutralMaskTexture);
    }

    public bool Render(CommandList cl,Texture main,Texture palette,Texture noise,Texture grab,
        float rain,float light,Vector4 spriteRect,Vector4 lightDirPixel,float fogAmount,float waterLevel,
        float grime,float swarmRoom,bool wetTerrain,float cloudsSpeed,MainForm.PreviewRuntimeSettingsBridge s,
        float heatWaveAmount,bool rimFix,Vector4 atmosphereColor,TextureView gameplayRippleMask)
    {
        if(cl==null||main==null||palette==null||noise==null||grab==null||heatWaveAmount<=0)return false;
        Array.Clear(p,0,p.Length);
        p[0]=rain;p[1]=light;p[2]=fogAmount;p[3]=waterLevel;
        p[4]=grime;p[5]=swarmRoom;p[6]=wetTerrain?1f:0f;p[7]=cloudsSpeed;
        // RoomCamera.cs:896-900. LevelHeat contains the current source colour-adjustment tail itself.
        p[8]=1f-Math.Clamp(s?.Darkness??0,0,1);p[9]=1f+Math.Clamp(s?.Contrast??0,0,1)*2f;
        p[10]=1f-Math.Clamp(s?.Desaturation??0,0,1);p[11]=360f*Math.Clamp(s?.Hue??0,0,1);
        p[12]=Math.Clamp(s?.Brightness??0,0,1);p[13]=Math.Clamp(heatWaveAmount,0,1)*.5f;p[14]=rimFix?1f:0f;
        p[16]=spriteRect.X;p[17]=spriteRect.Y;p[18]=spriteRect.Z;p[19]=spriteRect.W;
        p[20]=lightDirPixel.X;p[21]=lightDirPixel.Y;p[22]=lightDirPixel.Z;p[23]=lightDirPixel.W;
        p[24]=atmosphereColor.X;p[25]=atmosphereColor.Y;p[26]=atmosphereColor.Z;p[27]=atmosphereColor.W;
        p[28]=1f/Math.Max(1u,main.Width);p[29]=1f/Math.Max(1u,main.Height);p[30]=main.Width;p[31]=main.Height;
        cl.UpdateBuffer(cb,0,p);

        var set=BindingFor(main,palette,noise,grab,gameplayRippleMask??neutralMaskView);
        cl.SetPipeline(pipe);cl.SetVertexBuffer(0,vb);cl.SetIndexBuffer(ib,IndexFormat.UInt16);cl.SetGraphicsResourceSet(0,set);cl.DrawIndexed(6,1,0,0,0);
        RuntimeObjectLog.WriteOnceInterpolated("EFFECT-RUNTIME","HeatWave","RoomEffect","RainWorld.cs LevelHeat=Futile/LevelColor+levelheat; shaders/LevelColor.shader",
            $"source LevelColor+levelheat pass; authored={heatWaveAmount:0.###}; levelGraphic.alpha={p[13]:0.###}; WetTerrain={wetTerrain}; water={waterLevel:0.###}; rimFix={(rimFix?1:0)}; colour adjustments remain inside LevelHeat");
        return true;
    }
    internal static void PrewarmShaderBytecode()
    {
        _=Compile(Hlsl,"VSMain","vs_5_0");
        _=Compile(Hlsl,"PSMain","ps_5_0");
    }


    private static byte[] Compile(string source,string entry,string profile)


        => RexD3DShaderCache.GetOrCompile("RainWorldHeatWaveRenderer",source,entry,profile,()=>CompileUncached(source,entry,profile));


    private static byte[] CompileUncached(string source,string entry,string profile)
    {
        byte[] src=Encoding.ASCII.GetBytes(source);var pin=GCHandle.Alloc(src,GCHandleType.Pinned);IntPtr code=IntPtr.Zero,err=IntPtr.Zero;
        try
        {
            int hr=D3DCompile(pin.AddrOfPinnedObject(),(UIntPtr)src.Length,"RVE_LevelColor_levelheat_Source.hlsl",IntPtr.Zero,IntPtr.Zero,entry,profile,1u<<11,0,out code,out err);
            if(hr<0||code==IntPtr.Zero)
            {
                string msg="";if(err!=IntPtr.Zero)try{object eo=Marshal.GetObjectForIUnknown(err);var eb=(ID3DBlob)eo;int len=checked((int)eb.GetBufferSize().ToUInt64());if(len>0)msg=Marshal.PtrToStringAnsi(eb.GetBufferPointer(),len)??"";Marshal.ReleaseComObject(eo);}catch{}
                throw new InvalidOperationException("D3DCompile LevelColor+levelheat source failed 0x"+hr.ToString("X8")+" "+msg);
            }
            object obj=Marshal.GetObjectForIUnknown(code);var blob=(ID3DBlob)obj;try{int len=checked((int)blob.GetBufferSize().ToUInt64());byte[] r=new byte[len];Marshal.Copy(blob.GetBufferPointer(),r,0,len);return r;}finally{Marshal.ReleaseComObject(obj);}
        }
        finally{if(err!=IntPtr.Zero)Marshal.Release(err);if(code!=IntPtr.Zero)Marshal.Release(code);if(pin.IsAllocated)pin.Free();}
    }

    public void Dispose()
    {
        foreach(var b in bindings)try{b.Dispose();}catch{}bindings.Clear();try{neutralMaskView?.Dispose();}catch{}try{neutralMaskTexture?.Dispose();}catch{}
        try{cb?.Dispose();}catch{}try{vb?.Dispose();}catch{}try{ib?.Dispose();}catch{}try{pipe?.Dispose();}catch{}try{layout?.Dispose();}catch{}try{vs?.Dispose();}catch{}try{ps?.Dispose();}catch{}
    }
}
