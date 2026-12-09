using System;
using System.Numerics;
using Veldrid;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// RoomRain / BulletDrip Items-container sprites. The fullscreen DeathRain mask and BulletRain
// GrabShaders passes remain owned by their dedicated GPU renderers; this partial owns only the
// real Futile splash sprites that Rain World inserts into RoomCamera "Items".
internal sealed partial class RainWorldPlacedObjectRuntimeRenderer
{
    private readonly Random roomRainVisualRandom=new Random(0x5241494E);

    public bool RenderRoomRainItemsLayer(CommandList cl,LevelDocument doc,int cam,int targetW,int targetH,RuntimeAtmosphereLayer atmosphere,byte[] paletteBytes)
    {
        if(cl==null||doc==null||atmosphere==null)return false;
        bool any=false;
        float camX=0f,camY=0f,rawCamX=0f,rawCamY=0f;
        float screenW=Math.Max(1f,targetW-34f);
        if(doc.Cameras!=null&&cam>=0&&cam<doc.Cameras.Count)
        {
            Vector2 runtimeCam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,cam);
            rawCamX=runtimeCam.X;rawCamY=runtimeCam.Y;
            camX=rawCamX+(1400f-screenW)*.5f;
            camY=rawCamY+18f;
        }

        // RoomRain.DrawSprites(): 1..splashes-1. Every slot gets up to five attempts to choose an
        // exposed top-of-solid splash tile that is above water and visible in the current camera.
        if(atmosphere.EffectiveRoomRainIntensity>0f)
        {
            var tiles=atmosphere.RainSplashTiles;
            int allocated=(tiles?.Count??0)*2/Math.Max(1,doc.Cameras?.Count??1);
            float splashSize=atmosphere.RoomRainSplashSize;
            Vector4 fog=PalettePixel(paletteBytes,1,7);
            for(int index=1;index<allocated;index++)
            {
                Vector2 world=default;bool visible=false;
                if(tiles!=null&&tiles.Count>0)
                {
                    for(int attempt=0;attempt<5;attempt++)
                    {
                        var tile=tiles[roomRainVisualRandom.Next(0,tiles.Count)];
                        Vector2 middle=new(tile.X*20f+10f,tile.Y*20f+10f);
                        float water=atmosphere.WaterRuntimeActive&&atmosphere.Water!=null?atmosphere.Water.DetailedWaterLevel(middle):float.NegativeInfinity;
                        // RoomCamera.IsVisibleAtCameraPosition(): CamPos.x+188 .. +188+sSize.x,
                        // CamPos.y+18 .. +18+768. The authored camera positions already include the
                        // old 1024-wide horizontal framing offset (e.g. -160 in widescreen rooms).
                        bool inCam=middle.X>rawCamX+188f&&middle.X<rawCamX+188f+screenW&&middle.Y>rawCamY+18f&&middle.Y<rawCamY+18f+768f;
                        if(middle.Y>water&&inCam)
                        {
                            world=new Vector2(middle.X+Lerp(-10f,10f,(float)roomRainVisualRandom.NextDouble()),middle.Y+10f);
                            visible=true;break;
                        }
                    }
                }
                if(!visible)continue;
                bool ninety=index<allocated/2;
                float rotation=ninety?Lerp(-45f,45f,(float)roomRainVisualRandom.NextDouble()):Lerp(-25f,25f,(float)roomRainVisualRandom.NextDouble());
                float scaleX;
                if(ninety)scaleX=(roomRainVisualRandom.NextDouble()<.5?-1f:1f)*splashSize;
                else scaleX=Lerp(-1f,1f,(float)roomRainVisualRandom.NextDouble())*splashSize;
                Vector4 col=Lerp(fog,new Vector4(1,1,1,1),(float)roomRainVisualRandom.NextDouble()*atmosphere.EffectiveRoomRainIntensity);
                if(DrawFutileSprite(cl,ninety?"90DegreeSplash":"TallSplash",world,scaleX,splashSize,rotation,col,.5f,ninety?.2f:.1f,camX,camY,targetW,targetH))any=true;
            }
        }

        // BulletDrip sprite 1: real RainSplash in Items. Sprite 0 (the long streak) is drawn later
        // in GrabShaders by RainWorldBulletRainRenderer so it samples the correct current framebuffer.
        float timeStacker=atmosphere.RenderTimeStacker;
        var drops=atmosphere.BulletRainParticles;
        if(drops!=null)foreach(var d in drops)
        {
            float falling=Lerp(d.LastFalling,d.Falling,timeStacker);
            float scale=MathF.Sin(falling*MathF.PI)*.4f;
            if(MathF.Abs(scale)<=.0001f)continue;
            Vector2 tip=d.MoveTip?Vector2.Lerp(d.SkyPos,d.Pos,timeStacker):d.Pos;
            if(DrawFutileSprite(cl,"RainSplash",tip,scale,scale,(float)roomRainVisualRandom.NextDouble()*360f,new Vector4(1,1,1,1),.5f,.5f,camX,camY,targetW,targetH))any=true;
        }
        return any;
    }
}
