using System;
using System.Drawing;
using System.Numerics;
using System.Linq;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World runtime state for Preview Edit Mode.
// This class intentionally does NOT draw atmosphere with ImGui. 0.3.29 did that and was wrong:
// Rain World's Clouds/Grime are part of Futile/LevelColor, rain is DeathRain over a shelter mask,
// and water is WaterTriangleMesh + WaterSurface/DeepWater. The GPU host consumes this state.
internal sealed class RuntimeAtmosphereLayer : IDisposable
{
    public bool ShowEffects = true;
    public bool CloudMovement = true;
    public float CloudMovementSpeed = 1f;
    public float EffectsSpeed = 1f;
    // Edit Mode Preview-only pause. Keep the configured speed intact so Resume Effects returns
    // to the exact prior speed instead of treating 0x as the user's saved preference.
    public bool EffectsPaused;
    public bool Rain;
    public float RainIntensity = 0.5f;
    public bool WaterPhysics = true;
    public bool CeilingDrips = false;
    public float CeilingDripsIntensity = 0.5f;
    public float CycleStartUp = 0f;
    // Preview RainCycle scrubber. 0..1 is the real RainMeter cycle (white HUD circles drain);
    // 1..2 is an editor-only post-cycle extension used to expose RoomCamera day/night states that
    // cannot be reached by a zero/no-rain cycle. The extension is visualized with blue circles.
    public float CyclePhase = 0.5f;
    public const int RainMeterTicksPerCircle = 1200; // HUD.RainMeter source: 1200 ticks = 30 seconds at 40 Hz.
    public const int PreviewRainMeterCircleCount = 20; // 10-minute neutral preview cycle; RainMeter itself caps at 30.
    public int PreviewCycleLengthTicks => PreviewRainMeterCircleCount * RainMeterTicksPerCircle;
    public float CycleElapsed01 => Math.Clamp(CyclePhase,0f,1f);
    public float CycleAmountLeft => 1f-CycleElapsed01;
    public float NightExtension01 => Math.Clamp(CyclePhase-1f,0f,1f);
    public bool NightExtensionActive => CyclePhase>1.00001f;
    public int PreviewCycleTimerTicks => (int)MathF.Round(CycleElapsed01*PreviewCycleLengthTicks);
    // RoomCamera.UpdateDayNightPalette's visible authored section starts at 1320 and reaches terminal
    // night at 1320*1.92. The synthetic blue extension maps exactly across that visible interval.
    public float PreviewDayNightCounter => !NightExtensionActive?0f:1320f+(1320f*1.92f-1320f)*NightExtension01;
    // Preview-only GlobalRain.flood displacement for Flood/FloodAndRain, expressed in room tiles.
    // Rain World keeps Water.originalWaterLevel as the authored base and ADDS flood above it.
    public float PreviewFloodRiseTiles = 0f;

    private const double FixedStep = 1.0 / 40.0; // RainWorldGame.framesPerSecond
    private double accumulator;
    private double shaderSeconds;
    private double fastForwardRemainder;
    private double settingsAge = 999.0;
    private MainForm.PreviewRuntimeSettingsBridge settings = new MainForm.PreviewRuntimeSettingsBridge();
    private string settingsDocument = string.Empty;

    private readonly Random random = new Random(0x52564530);
    private RuntimeWaterSurface water;
    private RuntimeWaterLevelCycle waterCycle;
    private RuntimeWaterFluxController waterFlux;
    private bool waterRuntimeActive;
    // GlobalRain flood state used by RoomRain.FloodLevel. Preview's Rain toggle represents
    // TimeUntilRain <= 0 / active death-rain for this direct runtime preview.
    private float globalFlood;
    private float globalFloodSpeed;
    private float globalFloodLerpSpeed = .2f;
    private bool floodRainHit;
    private string floodLogState = string.Empty;
    private string rainEffectLogState = string.Empty;
    internal static RuntimeAtmosphereLayer Active { get; private set; }
    private Bitmap shelterMask;
    private int shelterMaskRevision = int.MinValue;
    private int shelterMaskWaterLevel = int.MinValue;
    private bool shelterMaskHasWater;
    private int shelterMaskDevToolsRevision = int.MinValue;
    private readonly System.Collections.Generic.List<RuntimeWaterDrip> ceilingDrips = new();
    private readonly System.Collections.Generic.List<RuntimeBulletDrip> bulletDrips = new();
    private readonly System.Collections.Generic.List<System.Drawing.Point> rainSplashTiles = new();
    private int[] rainReach = Array.Empty<int>();
    private float rainDirection;
    private float lastRainDirection;
    private float rainDirectionTarget;
    private int heavyRainTimer;
    private int bulletRainTimer;
    private float globalRainIntensity;
    private float globalBulletRainDensity;
    private float globalRainRumble;
    private float globalRainScreenShake;
    private float roomRainIntensity;
    private float lastRoomRainIntensity;
    private float cameraScreenShake;
    private float cameraMicroShake;
    private Vector2 cameraShakeOffset;
    private readonly System.Collections.Generic.List<System.Drawing.Point> ceilingTiles = new();
    private string ceilingTilesDocument = string.Empty;
    private bool ceilingDripsIntensityInitialized;
    private float waterGlitterCycle;
    private float lastWaterGlitterCycle;

    public MainForm.PreviewRuntimeSettingsBridge CurrentSettings => settings;

    // ProcessManager.Update(): shadersTime += deltaTime * TimeSpeedFac;
    // Shader.SetGlobalFloat(_RAIN, shadersTime / 5f)
    public float ShaderRainTime => (float)(shaderSeconds / 5.0);
    // 40 Hz preview runtime clock; used where Rain World reads room.syncTicker.
    public double RuntimeTime => shaderSeconds;
    public float CloudShaderSpeed => CloudMovement && ShowEffects && !EffectsPaused ? Math.Clamp(CloudMovementSpeed, 0f, 4f) : 0f;
    // RoomRain.intensity after the vanilla GlobalRain passive-effect calculation and local room cap.
    // Preview's Rain toggle remains a direct end-cycle override; authored Light/Heavy/Bullet effects run
    // independently when it is off.
    public float EffectiveRoomRainIntensity => Math.Clamp(roomRainIntensity,0f,1f);
    public float DeathRainShaderIntensity => Math.Clamp(EffectiveRoomRainIntensity / 0.5f, 0f, 1f);
    public float GlobalRainIntensity => globalRainIntensity;
    public float GlobalBulletRainDensity => globalBulletRainDensity;
    public float GlobalRainRumble => globalRainRumble;
    public float GlobalRainScreenShake => globalRainScreenShake;
    public Vector2 CameraShakeOffset => cameraShakeOffset;
    public bool HasRoomRainVisual => EffectiveRoomRainIntensity>0.000001f;
    public bool HasBulletRainVisual => bulletDrips.Count>0;
    public float RoomRainSplashSize => MathF.Pow(InverseLerp(0f,.5f,EffectiveRoomRainIntensity),2f);
    public RuntimeWaterSurface Water => water;
    public RuntimeWaterLevelCycle WaterCycle => waterCycle;
    public bool WaterRuntimeActive => waterRuntimeActive && water != null;
    public float GlobalFlood => globalFlood;
    public float GlobalFloodSpeed => globalFloodSpeed;
    // Room.Loaded PrecycleModule source values. These are world-global drainworld controls,
    // deliberately kept separate from the local RoomRain.flood preview surface.
    public int FastFloodDrainCounterContribution { get; private set; }
    public int FastFloodPullDownEncodedY { get; private set; }
    public bool FloodRainHit => floodRainHit;
    public int ShelterMaskRevision => shelterMaskRevision;
    public System.Collections.Generic.IReadOnlyList<RuntimeWaterDrip> CeilingDripParticles => ceilingDrips;
    public System.Collections.Generic.IReadOnlyList<RuntimeBulletDrip> BulletRainParticles => bulletDrips;
    public System.Collections.Generic.IReadOnlyList<System.Drawing.Point> RainSplashTiles => rainSplashTiles;
    public int RainSplashSpriteCount
    {
        get
        {
            int cams=Math.Max(1,RuntimeCameraCount);
            int splashes=rainSplashTiles.Count*2/cams;
            // RoomRain.DrawSprites loops index 1 < splashes even though InitiateSprites allocates
            // 1+splashes. Preserve that exact off-by-one behavior.
            return Math.Max(0,splashes-1);
        }
    }
    private int RuntimeCameraCount=1;
    public float RainDirection => rainDirection;
    public float LastRainDirection => lastRainDirection;
    // RainWorldGame interpolation factor used by IDrawable.DrawSprites(timeStacker).
    // The fixed 40 Hz accumulator is the standalone preview equivalent of Unity's timeStacker.
    public float RenderTimeStacker => (float)Math.Clamp(accumulator / FixedStep, 0.0, 1.0);
    public float CycleHour24 => CycleElapsed01*24f; // compatibility helper; Preview UI no longer exposes AM/PM.

    public void Reset()
    {
        Active=this;
        accumulator = 0;
        shaderSeconds = 0;
        fastForwardRemainder = 0;
        EffectsPaused = false;
        settingsAge = 999.0;
        settingsDocument = string.Empty;
        water = null;
        waterCycle = new RuntimeWaterLevelCycle(random);
        waterFlux = new RuntimeWaterFluxController();
        waterRuntimeActive = false;
        globalFlood = globalFloodSpeed = 0f;
        globalFloodLerpSpeed = .2f;
        floodRainHit = false;
        PreviewFloodRiseTiles = 0f;
        floodLogState = string.Empty;
        rainEffectLogState = string.Empty;
        DisposeShelterMask();
        shelterMaskRevision = int.MinValue;
        shelterMaskWaterLevel = int.MinValue;
        shelterMaskHasWater = false;
        shelterMaskDevToolsRevision = int.MinValue;
        ceilingDrips.Clear();
        bulletDrips.Clear();
        rainSplashTiles.Clear();
        rainReach = Array.Empty<int>();
        heavyRainTimer=bulletRainTimer=0;
        globalRainIntensity=globalBulletRainDensity=globalRainRumble=globalRainScreenShake=0f;
        roomRainIntensity=lastRoomRainIntensity=0f;
        cameraScreenShake=cameraMicroShake=0f;cameraShakeOffset=Vector2.Zero;
        ceilingTiles.Clear();
        ceilingTilesDocument = string.Empty;
        ceilingDripsIntensityInitialized = false;
        waterGlitterCycle = lastWaterGlitterCycle = 0f;
    }

    public void Update(float frameDt, MainForm core, bool active)
    {
        Active=this;
        if (core == null || core.Document == null || !active)
        {
            accumulator = 0;
            return;
        }

        string doc = core.Document.FilePath ?? string.Empty;
        settingsAge += frameDt;
        bool documentChanged = !string.Equals(doc, settingsDocument, StringComparison.OrdinalIgnoreCase);
        if (documentChanged)
        {
            accumulator = 0;
            shaderSeconds = 0;
            fastForwardRemainder = 0;
            water = null;
            globalFlood = globalFloodSpeed = 0f;
            globalFloodLerpSpeed = .2f;
            floodRainHit = false;
            PreviewFloodRiseTiles = 0f;
            floodLogState = string.Empty;
            rainEffectLogState = string.Empty;
            DisposeShelterMask();
            shelterMaskRevision = int.MinValue;
            shelterMaskDevToolsRevision = int.MinValue;
            ceilingDrips.Clear();
            bulletDrips.Clear();
            rainSplashTiles.Clear();
            rainReach = Array.Empty<int>();
            heavyRainTimer=bulletRainTimer=0;
            globalRainIntensity=globalBulletRainDensity=globalRainRumble=globalRainScreenShake=0f;
            roomRainIntensity=lastRoomRainIntensity=0f;
            cameraScreenShake=cameraMicroShake=0f;cameraShakeOffset=Vector2.Zero;
            ceilingTiles.Clear();
            ceilingTilesDocument = string.Empty;
            ceilingDripsIntensityInitialized = false;
        }
        if (documentChanged || settingsAge >= 0.75)
        {
            settingsDocument = doc;
            settingsAge = 0;
            try { settings = IntegratedDevToolsRuntime.Apply(core.ImGuiGetPreviewRuntimeSettings() ?? new MainForm.PreviewRuntimeSettingsBridge()); }
            catch { settings = new MainForm.PreviewRuntimeSettingsBridge(); }
            if (!ceilingDripsIntensityInitialized)
            {
                CeilingDripsIntensity = Math.Clamp(settings.CeilingDrips, 0f, 1f);
                ceilingDripsIntensityInitialized = true;
            }
        }

        // DevTools edits are live and must not wait for the room-settings polling interval.
        settings = IntegratedDevToolsRuntime.Apply(settings);

        if (!active)
        {
            accumulator = 0;
            return;
        }

        // Room.AddWater/Room.Loaded is existence, not simulation. Keep authored Water alive even
        // when EffectsSpeed is zero and no 40 Hz FixedUpdate will run.
        RuntimeCameraCount=Math.Max(1,core.Document.Cameras?.Count??1);
        EnsureWaterRuntime(core);

        // RoomRain constructs/generates its shelter texture before it starts updating. Keep the
        // realized front-geometry rainReach current BEFORE BulletDrip/ThrowAroundObjects tick.
        EnsureShelterMask(core);
        EnsureCeilingTiles(core);

        float speed = EffectsPaused ? 0f : Math.Clamp(EffectsSpeed, 0f, 4f);
        accumulator += Math.Clamp(frameDt, 0f, 0.1f) * speed;
        int safety = 0;
        while (accumulator >= FixedStep && safety++ < 8)
        {
            accumulator -= FixedStep;
            shaderSeconds += FixedStep;
            FixedUpdate(core);
        }

    }

    // Edit Mode Preview timeline fast-travel. This is deliberately forward-only: the UI can
    // re-anchor/reset its 0..30 second thumb without ever rewinding room runtime state.
    // A full 30 second sweep is 1200 Rain World 40 Hz ticks.
    public void FastForwardEffects(double seconds, MainForm core)
    {
        // The inspector is only reachable from a runtime Preview view. Rendered-preview-only
        // mode intentionally keeps core.PreviewMode off, but still owns a valid runtime snapshot.
        if(seconds<=0 || core==null || core.Document==null)return;
        Active=this;
        EnsureWaterRuntime(core);
        EnsureShelterMask(core);
        EnsureCeilingTiles(core);
        fastForwardRemainder+=seconds;
        int safety=0;
        const int maxTicksPerCall=1600; // >30s at 40 Hz; one complete slider sweep fits exactly.
        while(fastForwardRemainder+1e-9>=FixedStep && safety++<maxTicksPerCall)
        {
            fastForwardRemainder-=FixedStep;
            shaderSeconds+=FixedStep;
            FixedUpdate(core);
        }
        if(fastForwardRemainder<0)fastForwardRemainder=0;
    }

    private void FixedUpdate(MainForm core)
    {
        // Room.Update(): lastWaterGlitterCycle = waterGlitterCycle; waterGlitterCycle -= 1/60f.
        lastWaterGlitterCycle = waterGlitterCycle;
        waterGlitterCycle -= 0.0166666675f;
        UpdateCeilingDrips(core);
        UpdateCycleEndRain(core.Document);
        UpdateGlobalFlood(core.Document);
        // Flood/FloodAndRain preview can require Water even without authored base water. Re-evaluate
        // existence after the direct preview water-level state changes so preview does not lag a frame.
        EnsureWaterRuntime(core);
        waterCycle ??= new RuntimeWaterLevelCycle(random);
        waterFlux ??= new RuntimeWaterFluxController();
        waterCycle.Update(random);
        waterFlux.Update();
        var waterState=IntegratedDevToolsRuntime.State;
        if(WaterRuntimeActive&&core.Document!=null)
            water.Update(core.Document,settings,waterState,waterCycle,waterFlux,WaterPhysics,globalFlood,globalFloodLerpSpeed,floodRainHit,globalRainIntensity,globalRainScreenShake,0f);
        // Room update evaluates WaterFluxState/FloodLevel before RoomCamera.Update consumes roomShake.
        UpdateCameraShake();
    }

    private void UpdateCameraShake()
    {
        string danger=settings?.DangerType??string.Empty;
        bool aerie=danger.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase);
        bool dangerAllowsRainShake=!string.IsNullOrWhiteSpace(danger)&&!danger.Equals("None",StringComparison.OrdinalIgnoreCase);
        float rumble=Math.Clamp(settings?.RumbleIntensity??1f,0f,1f);

        // RoomCamera.Update lines 644-687. screenShake is persistent camera state: RainCycle only
        // raises it when larger; the camera then jitters by a UNIT random vector * 8*screenShake and
        // decays .025 (<=1) or .7 (>1). Aerie ignores local RumbleIntensity.
        if(dangerAllowsRainShake&&cameraScreenShake<globalRainScreenShake)
            cameraScreenShake=globalRainScreenShake*(aerie?1f:rumble);
        if(aerie)cameraScreenShake=globalRainScreenShake;

        Vector2 UnitRandom()
        {
            float ang=(float)random.NextDouble()*MathF.PI*2f;
            // RW Custom.DegToVec(angle): (sin,cos). Uniform angle makes orientation equivalent,
            // but retain source orientation explicitly.
            return new Vector2(MathF.Sin(ang),MathF.Cos(ang));
        }
        Vector2 screenOffset=cameraScreenShake>0f?UnitRandom()*(8f*cameraScreenShake):Vector2.Zero;
        if(cameraScreenShake>0f)
            cameraScreenShake=cameraScreenShake<=1f?Math.Max(cameraScreenShake-.025f,0f):Math.Max(cameraScreenShake-.7f,1f);

        // Passive Light/Heavy rain does not set GlobalRain.MicroScreenShake; WaterFlux.roomShake is
        // nevertheless fed into this same field after its normal .025 decay, exactly as RoomCamera.
        cameraMicroShake=Math.Max(cameraMicroShake-.025f,0f);
        float fluxShake=waterFlux?.RoomShake??0f;
        if(fluxShake>cameraMicroShake)cameraMicroShake=Math.Clamp(fluxShake,0f,1f);
        Vector2 microOffset=cameraMicroShake>0f?UnitRandom()*(8f*cameraMicroShake*(float)random.NextDouble()):Vector2.Zero;
        cameraShakeOffset=screenOffset+microOffset;
    }

    private void EnsureWaterRuntime(MainForm core)
    {
        if(core?.Document==null){waterRuntimeActive=false;water=null;return;}
        bool cycleForcesWater=IntegratedDevToolsRuntime.HasObject("WaterCycleBottom")||IntegratedDevToolsRuntime.HasObject("WaterCycleTop");
        string danger=settings?.DangerType??string.Empty;
        bool floodDanger=danger.Equals("Flood",StringComparison.OrdinalIgnoreCase)||danger.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase);
        bool fluxForcesWater=IntegratedDevToolsRuntime.Amount("WaterFluxMaxLevel")>0f;
        // Room.Loaded(): authored Water and WaterCycle markers create Water immediately.
        // Preview Flood/FloodAndRain always realizes a base Water surface so the Water Level control
        // can operate even when the room TXT has no authored Water. The forced base remains -10.
        bool floodForcesWater=floodDanger;
        bool forceBaseWater=cycleForcesWater||floodForcesWater;
        bool shouldHaveWater=core.Document.HasWater||forceBaseWater;
        waterRuntimeActive=shouldHaveWater;
        if(!shouldHaveWater){water=null;return;}
        if(water==null||!water.Matches(core.Document,forceBaseWater))
        {
            water=new RuntimeWaterSurface(core.Document,random,forceBaseWater);
            RuntimeObjectLog.Write("WATER-RUNTIME-CREATE","Water","Room.AddWater/Room.Loaded/RoomRain","Water",$"doc={System.IO.Path.GetFileName(core.Document.FilePath??string.Empty)} level={core.Document.WaterLevel} authored={core.Document.HasWater} forcedByCycle={cycleForcesWater} forcedByFlood={floodForcesWater} forcedByFlux={fluxForcesWater} physics={WaterPhysics} points={water.TotalPoints}");
        }
        // DevTools can remove Toxic Brine while EffectsSpeed is 0; keep cleanup frame-live rather
        // than waiting for the next 40 Hz Water.Update tick.
        water.SyncLiveBrineEffect();
    }



    private void UpdateGlobalFlood(LevelDocument doc)
    {
        // Room.Loaded(): both FastFlood effects are gated by ModManager.PrecycleModule and mutate
        // GlobalRain's drainworld state, not RoomRain.flood. Standalone Preview has no World graph,
        // so preserve the exact encoded values without inventing a local-water substitute.
        float fastDrain=IntegratedDevToolsRuntime.Amount("FastFloodDrain");
        FastFloodDrainCounterContribution=(int)(fastDrain*4800f);
        float pull=IntegratedDevToolsRuntime.Amount("FastFloodPullDown");
        FastFloodPullDownEncodedY=(int)(InverseLerp(.5f,1f,pull)*1000f)+(int)(InverseLerp(.49999f,0f,pull)*-1000f);
        if(IntegratedDevToolsRuntime.GetEffect("FastFloodDrain")!=null||IntegratedDevToolsRuntime.GetEffect("FastFloodPullDown")!=null)
            RuntimeObjectLog.WriteOnceInterpolated("WORLD-EFFECT","FastFloodDrain/FastFloodPullDown","Room.Loaded","GlobalRain drainworld",$"0.3.300 source values: drainCounterAdd={FastFloodDrainCounterContribution}, pullDownY={FastFloodPullDownEncodedY}; standalone preview has no AbstractRoom/WorldCoordinate drainworld graph, so no fake local flood is applied");

        string danger=settings?.DangerType??string.Empty;
        bool floodDanger=danger.Equals("Flood",StringComparison.OrdinalIgnoreCase)||danger.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase);
        // Rain World RoomRain.FloodLevel preserves Water.originalWaterLevel and adds GlobalRain.flood.
        // The old REX control treated its value as an absolute target and could therefore pull an
        // authored water surface DOWN as soon as Danger Type changed to Flood. Preview now exposes
        // only the flood displacement above the authored/base surface.
        globalFloodLerpSpeed=1f;
        if(!floodDanger||doc==null)
        {
            globalFlood=0f;globalFloodSpeed=0f;floodRainHit=false;
        }
        else
        {
            float maxRise=Math.Max(0,RainWorldRoomSpace.RuntimeHeight(doc)+25);
            PreviewFloodRiseTiles=Math.Clamp(PreviewFloodRiseTiles,0f,maxRise);
            globalFlood=PreviewFloodRiseTiles*20f;globalFloodSpeed=0f;
            // AlternateSurfaceFloodLevel is gated by rain-start/drainworld in source. A non-zero
            // manual preview flood is our stand-in for that active GlobalRain flood state.
            floodRainHit=globalFlood>0.0001f;
        }
        string key=$"{danger}|{MathF.Round(PreviewFloodRiseTiles)}|{MathF.Round(globalFlood)}";
        if(!string.Equals(key,floodLogState,StringComparison.Ordinal))
        {
            floodLogState=key;
            RuntimeObjectLog.Write("FLOOD-RUNTIME","RoomRain","GlobalRain.flood + originalWaterLevel","WaterLevelCycle",$"danger={danger} floodRiseTiles={PreviewFloodRiseTiles:0.###} floodPx={globalFlood:0.###} authoredWater={(doc?.HasWater==true?doc.WaterLevel:-10)} cycle={waterCycle?.CurrentStage.ToString()??"n/a"} cycleFrac={(waterCycle?.WaterHeightFraction??0f):0.###}");
        }
    }



    internal sealed class RuntimeWaterLevelCycle
    {
        internal enum Stage { Rise,Max,Fall,Min }
        public Stage CurrentStage; public float StageDuration,TimeInStage,LastTimeInStage;
        public float TimeLeftInStage=>StageDuration-TimeInStage;
        public float StageFraction=>StageDuration<=0?0:TimeInStage/StageDuration;
        public float WaterHeightFraction=>CurrentStage switch{Stage.Rise=>SmoothStep(0,1,StageFraction),Stage.Max=>1f,Stage.Fall=>SmoothStep(1,0,StageFraction),_=>0f};
        public RuntimeWaterLevelCycle(Random r){CurrentStage=r.NextDouble()<.5?Stage.Max:Stage.Min;StageDuration=RangeFor(CurrentStage,r);TimeInStage=(float)r.NextDouble()*StageDuration;}
        public void Update(Random r){LastTimeInStage=TimeInStage;TimeInStage+=.025f;if(TimeInStage>=StageDuration){CurrentStage=CurrentStage==Stage.Min?Stage.Rise:(Stage)((int)CurrentStage+1);LastTimeInStage=TimeInStage=0;StageDuration=RangeFor(CurrentStage,r);}}
        private static float RangeFor(Stage s,Random r){return s switch{Stage.Rise=>7f,Stage.Fall=>8f,Stage.Max=>8f+(float)r.NextDouble()*2f,_=>8f+(float)r.NextDouble()*2f};}
        private static float SmoothStep(float a,float b,float t){t=Math.Clamp((t-a)/(b-a),0f,1f);return t*t*(3f-2f*t);}
    }

    internal sealed class RuntimeWaterFluxController
    {
        private float internalState=float.MinValue,overShooter; private int ticker; public float RoomShake;
        public void Update(){ticker++;if(IntegratedDevToolsRuntime.Amount("WaterFluxRumble")<=0f)RoomShake=0f;}
        public float FluxWaterLevel(LevelDocument doc)
        {
            float max=IntegratedDevToolsRuntime.Amount("WaterFluxMaxLevel"),min=IntegratedDevToolsRuntime.Amount("WaterFluxMinLevel");if(min>max)(min,max)=(max,min);
            float state=WaterFluxState();float h=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc))*22f;return Lerp((min+Math.Min(0,overShooter))*h-50f,(max+Math.Max(0,overShooter))*h-50f,state);
        }
        private float WaterFluxState()
        {
            // Rain World 1.11.8 reads WaterFluxFrequency into effectAmount1 here but never consumes
            // the local afterwards. Preserve that source quirk: the authored slider round-trips but
            // deliberately does not alter the controller waveform.
            float sourceFrequencyReadButUnused=IntegratedDevToolsRuntime.Amount("WaterFluxFrequency");
            _=sourceFrequencyReadButUnused;
            float maxDelay=IntegratedDevToolsRuntime.Amount("WaterFluxMaxDelay"),minDelay=IntegratedDevToolsRuntime.Amount("WaterFluxMinDelay");float b1=100f+Lerp(280f,490f,Lerp(minDelay,maxDelay,.5f));float n1=Math.Max(0,maxDelay*1200f),n2=Math.Max(0,minDelay*1200f),period=b1+b1+n1+n2;float off=IntegratedDevToolsRuntime.Amount("WaterFluxOffset");if(off!=0)off=off>=.5f?5000f*Inv(.5f,1,off):-5000f*Inv(.5f,0,off);float speed=IntegratedDevToolsRuntime.Amount("WaterFluxSpeed");if(speed<=0)speed=1;float q=((ticker+off)*speed)%period;float target;if(q<b1){target=Lerp(0,1,Inv(0,b1,q));overShooter+=b1/1E8f;}else if(q<b1+n1){target=1;overShooter*=.995f;}else if(q<b1+n1+b1){target=Lerp(1,0,Inv(b1+n1,b1+n1+b1,q));overShooter-=b1/1E8f;}else{target=0;overShooter*=.995f;}if(internalState==float.MinValue){internalState=target;RoomShake=0;}else{float old=internalState;internalState=Lerp(internalState,target,.06f);RoomShake=Math.Abs(internalState-old)*100f*IntegratedDevToolsRuntime.Amount("WaterFluxRumble");}return internalState;
        }
        private static float Lerp(float a,float b,float t)=>a+(b-a)*t; private static float Inv(float a,float b,float v)=>Math.Clamp((v-a)/(b-a),0f,1f);
    }


    // Literal cycle-end rain pieces from GlobalRain + RoomRain + BulletDrip.
    // The previous Preview attempted only the DeathRain screen shader. The actual end-of-cycle storm
    // also maintains a pool of BulletDrip objects, which are the long physical rain streaks players see.
    private void UpdateCycleEndRain(LevelDocument doc)
    {
        if(doc==null)return;
        EnsureRainReach(doc);

        // GlobalRain.Update(): direction target changes randomly and the current direction then uses
        // both a .01 Lerp and a .0125 MoveTowards-style clamp every 40 Hz update.
        if(random.NextDouble()<0.025)rainDirectionTarget=Lerp(-1f,1f,(float)random.NextDouble());
        lastRainDirection=rainDirection;
        rainDirection=Lerp(rainDirection,rainDirectionTarget,.01f);
        if(rainDirection<rainDirectionTarget)rainDirection=Math.Min(rainDirection+.0125f,rainDirectionTarget);
        else if(rainDirection>rainDirectionTarget)rainDirection=Math.Max(rainDirection-.0125f,rainDirectionTarget);

        // GlobalRain passive room effects, literal 1.11.8 source. Preview has no TimeUntilRain clock,
        // so the ordinary approaching-rain baseline is zero; the authored room effects below are exact.
        float light=Math.Clamp(IntegratedDevToolsRuntime.Amount("LightRain"),0f,1f);
        float heavy=Math.Clamp(IntegratedDevToolsRuntime.Amount("HeavyRain"),0f,1f);
        float heavyFlux=Math.Clamp(IntegratedDevToolsRuntime.Amount("HeavyRainFlux"),0f,1f);
        float bullet=Math.Clamp(IntegratedDevToolsRuntime.Amount("BulletRain"),0f,1f);
        float bulletFlux=Math.Clamp(IntegratedDevToolsRuntime.Amount("BulletRainFlux"),0f,1f);
        // Recompute these every tick. Leaving rumble/shake latched here made Preview keep
        // trembling forever after HeavyRain was deleted or disabled.
        globalRainIntensity=0f;
        globalBulletRainDensity=0f;
        globalRainRumble=0f;
        globalRainScreenShake=0f;

        if(Rain)
        {
            // Direct preview of the death-rain endpoint. This is an editor transport control, not a
            // RoomEffect, and intentionally bypasses RoomSettings.RainIntensity as it did before.
            globalRainIntensity=Math.Clamp(RainIntensity,0f,1f);
            globalBulletRainDensity=Math.Clamp(RainIntensity,0f,1f);
        }
        else
        {
            float effectiveHeavy=heavy;
            if(heavyFlux>0f)
            {
                float plateau=1200f*heavyFlux;
                float ramp=60f;
                int period=Math.Max(1,(int)(ramp*2f+plateau*2f));
                heavyRainTimer=(heavyRainTimer+1)%period;
                if(heavyRainTimer<ramp)effectiveHeavy*=heavyRainTimer/ramp;
                else if(heavyRainTimer>=ramp+plateau&&heavyRainTimer<ramp*2f+plateau)
                    effectiveHeavy*=1f-(heavyRainTimer-(plateau+ramp))/ramp;
                else if(heavyRainTimer>=ramp*2f+plateau)effectiveHeavy=0f;
            }
            if(effectiveHeavy>0f)
            {
                globalRainIntensity=(1f+effectiveHeavy*4f)*.24f;
                globalRainRumble=effectiveHeavy*.2f;
                globalRainScreenShake=effectiveHeavy;
            }
            else if(light>0f)globalRainIntensity=light*.24f;

            float effectiveBullet=bullet;
            if(bulletFlux>0f)
            {
                float plateau=1200f*bulletFlux;
                float ramp=60f;
                int period=Math.Max(1,(int)(ramp*2f+plateau*2f));
                bulletRainTimer=(bulletRainTimer+1)%period;
                if(bulletRainTimer<ramp)effectiveBullet*=bulletRainTimer/ramp;
                else if(bulletRainTimer>=ramp+plateau&&bulletRainTimer<ramp*2f+plateau)
                    effectiveBullet*=1f-(bulletRainTimer-(plateau+ramp))/ramp;
                else if(bulletRainTimer>=ramp*2f+plateau)effectiveBullet=0f;
            }
            if(effectiveBullet>0f)globalBulletRainDensity=effectiveBullet;
        }

        string danger=settings?.DangerType??string.Empty;
        bool waterCycleMarkers=IntegratedDevToolsRuntime.HasObject("WaterCycleBottom")||IntegratedDevToolsRuntime.HasObject("WaterCycleTop");
        // Room.Loaded(): RoomRain exists for Rain/Flood/FloodAndRain/AerieBlizzard OR merely because
        // WaterCycleBottom/Top exists. The latter matters for passive BulletRain even with Danger=None.
        bool roomRainExists=danger.Equals("Rain",StringComparison.OrdinalIgnoreCase)||danger.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase)||danger.Equals("Flood",StringComparison.OrdinalIgnoreCase)||danger.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase)||waterCycleMarkers;
        if(!roomRainExists)roomRainIntensity=0f;
        else if(Rain)
        {
            // Editor's explicit storm toggle stays direct so authored cap 0 cannot hide the preview.
            roomRainIntensity=globalRainIntensity;
        }
        else
        {
            bool rainIntensityDanger=danger.Equals("Rain",StringComparison.OrdinalIgnoreCase)||danger.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase)||danger.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase);
            if(rainIntensityDanger)roomRainIntensity=Lerp(roomRainIntensity,globalRainIntensity,.2f);
            if(!danger.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase))roomRainIntensity=Math.Min(roomRainIntensity,Math.Clamp(settings?.RainIntensity??1f,0f,1f));
            else roomRainIntensity=Math.Min(roomRainIntensity,1f);
        }
        // RoomRain.Update assigns lastIntensity after the new intensity has been resolved.
        lastRoomRainIntensity=roomRainIntensity;

        string rainState=$"{danger}|L={light:0.###}|H={heavy:0.###}|HF={heavyFlux:0.###}|B={bullet:0.###}|BF={bulletFlux:0.###}|GI={globalRainIntensity:0.###}|BD={globalBulletRainDensity:0.###}|RI={roomRainIntensity:0.###}|R={Rain}";
        if(!string.Equals(rainState,rainEffectLogState,StringComparison.Ordinal))
        {
            rainEffectLogState=rainState;
            RuntimeObjectLog.Write("ROOMRAIN-EFFECTS","GlobalRain/RoomRain","GlobalRain.Update + RoomRain.Update","GrabShaders/Items",$"danger={danger} LightRain={light:0.###} HeavyRain={heavy:0.###} HeavyRainFlux={heavyFlux:0.###} BulletRain={bullet:0.###} BulletRainFlux={bulletFlux:0.###} globalIntensity={globalRainIntensity:0.###} bulletDensity={globalBulletRainDensity:0.###} roomIntensity={roomRainIntensity:0.###} rainDir={rainDirection:0.###} heavyTimer={heavyRainTimer} bulletTimer={bulletRainTimer}");
        }

        if(!roomRainExists)
        {
            bulletDrips.Clear();
            return;
        }

        // RoomRain.Update(): target = TileWidth * bulletRainDensity * RoomSettings.RainIntensity;
        // one BulletDrip is added OR removed per update, never instant-resized.
        int wanted=(int)(RainWorldRoomSpace.RuntimeWidth(doc)*globalBulletRainDensity*Math.Clamp(settings?.RainIntensity??1f,0f,1f));
        if(bulletDrips.Count<wanted)bulletDrips.Add(new RuntimeBulletDrip(random));
        else if(bulletDrips.Count>wanted)bulletDrips.RemoveAt(0);
        for(int i=0;i<bulletDrips.Count;i++)bulletDrips[i].Update(doc,rainReach,rainDirection,globalBulletRainDensity,random,water);
        ApplyRainPushAround(doc);
    }

    // RoomRain.ThrowAroundObjects() port for the standalone creature runtime. Physical props that do
    // not exist as realized BodyChunks in RVE cannot be pushed, but every realized creature chunk uses
    // the original exposed/covered rainReach test, water attenuation, impulses, stun and rainDeath.
    private void ApplyRainPushAround(LevelDocument doc)
    {
        var rt=RainWorldCreatureRuntime.Active;
        if(rt==null||doc==null||rainReach==null||rainReach.Length==0)return;
        float roomCap=Math.Clamp(settings?.RainIntensity??1f,0f,1f);
        if(roomCap==0f)return;
        float globalOutside=MathF.Pow(InverseLerp(.35f,.7f,globalRainIntensity),.8f);
        float globalInside=MathF.Pow(InverseLerp(.63f,.98f,globalRainIntensity),3.5f);
        string danger=settings?.DangerType??string.Empty;
        // RoomRain.InsidePushAround / OutsidePushAround exactly. FloodAndRain has outside push but
        // zero inside push; AerieBlizzard ignores the local RainIntensity multiplier.
        float inside=danger.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase)?globalInside:
            (danger.Equals("Rain",StringComparison.OrdinalIgnoreCase)?globalInside*roomCap:0f);
        float outside=danger.Equals("AerieBlizzard",StringComparison.OrdinalIgnoreCase)?globalOutside:
            ((danger.Equals("Rain",StringComparison.OrdinalIgnoreCase)||danger.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase))?globalOutside*roomCap:0f);
        if(outside<=0f&&inside<=0f)return;
        foreach(var creature in rt.Creatures)
        {
            if(creature==null||creature.Dead)continue;
            int chunkCount=Math.Max(1,creature.Chunks.Count);
            foreach(var ch in creature.Chunks)
            {
                Vector2 probe=ch.Pos+new Vector2(Lerp(-ch.Rad,ch.Rad,(float)random.NextDouble()),Lerp(-ch.Rad,ch.Rad,(float)random.NextDouble()));
                int tx=Math.Clamp((int)MathF.Floor(probe.X/20f),0,Math.Max(0,RainWorldRoomSpace.RuntimeWidth(doc)-1));
                int ty=(int)MathF.Floor(probe.Y/20f);
                float force=inside;bool exposed=false;
                if(rainReach[Math.Clamp(tx,0,rainReach.Length-1)]<ty){exposed=true;force=Math.Max(outside,inside);}
                if(water!=null)
                {
                    float wl=water.DetailedWaterLevel(ch.Pos);
                    force*=InverseLerp(wl-100f,wl,ch.Pos.Y);
                }
                if(force<=0f)continue;
                if(ch.ContactPoint.Y<0f)
                {
                    int side=0;
                    int lx=Math.Clamp(tx-1,0,rainReach.Length-1),rx=Math.Clamp(tx+1,0,rainReach.Length-1);
                    if(rainReach[lx]>=ty&&!IsSolid(doc,tx-1,ty))side--;
                    if(rainReach[rx]>=ty&&!IsSolid(doc,tx+1,ty))side++;
                    float deg=Lerp(-30f,30f,(float)random.NextDouble())+side*16f;
                    float rad=deg*MathF.PI/180f;
                    Vector2 dir=new(MathF.Sin(rad),MathF.Cos(rad));
                    ch.Vel+=dir*((float)random.NextDouble()*(exposed?9f:4f)*force)/Math.Max(.0001f,ch.Mass);
                }
                else ch.Vel.Y-=MathF.Pow((float)random.NextDouble(),5f)*16.5f*force/Math.Max(.0001f,ch.Mass);

                if(MathF.Pow((float)random.NextDouble(),1.2f)*2f*chunkCount<force)
                {
                    int upper=1+(int)(9f*force);
                    int stun=upper<=1?1:random.Next(1,upper);
                    creature.StunTicks=Math.Max(creature.StunTicks,stun);
                }
                if(ReferenceEquals(ch,creature.MainChunk))creature.RainDeath+=force/20f;
                if(force>.5f&&creature.RainDeath>1f&&random.NextDouble()<.025)creature.Dead=true;
                float downDeg=Lerp(90f,270f,(float)random.NextDouble())*MathF.PI/180f;
                ch.Vel+=new Vector2(MathF.Sin(downDeg),MathF.Cos(downDeg))*((float)random.NextDouble()*5f*inside);
            }
        }
    }

    private void EnsureRainReach(LevelDocument doc)
    {
        int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);
        if(rainReach!=null&&rainReach.Length==rw)return;
        rainReach=new int[Math.Max(0,rw)];
        rainSplashTiles.Clear();
        for(int x=0;x<rw;x++)
        {
            bool exposed=true;
            for(int y=rh-1;y>=0;y--)
            {
                if(exposed&&HasAnySolid(doc,x,y))
                {
                    exposed=false;
                    if(y<rh-1)rainSplashTiles.Add(new System.Drawing.Point(x,y));
                    rainReach[x]=y;
                }
            }
        }
    }

    internal sealed class RuntimeBulletDrip
    {
        public Vector2 Pos;
        public Vector2 SkyPos;
        public float LastFalling=1f;
        public float Falling=1f;
        public bool MoveTip;
        public float FallSpeed;
        public int Delay;
        public float SplashRotation;

        public RuntimeBulletDrip(Random rng){Delay=0;}

        public void Update(LevelDocument doc,int[] reach,float direction,float density,Random rng,RuntimeWaterSurface water)
        {
            LastFalling=Falling;
            Falling=Math.Min(1f,Falling+FallSpeed);
            SplashRotation=(float)rng.NextDouble()*360f;
            MoveTip=false;
            if(LastFalling<1f)return;
            --Delay;
            if(Delay>=1)return;
            Strike(doc,reach,direction,density,rng,water);
        }

        private void Strike(LevelDocument doc,int[] reach,float direction,float density,Random rng,RuntimeWaterSurface water)
        {
            int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);
            if(rw<=0||rh<=0)return;
            int x=rng.Next(0,rw);
            // BulletDrip.Strike source: failed sky/top tests return immediately and DO NOT reset delay,
            // causing the object to retry on the next update while delay remains <= 0.
            if(IsSolid(doc,x,rh-1))return;
            int y=(reach!=null&&x<reach.Length)?reach[x]:0;
            if(y>=rh)return;
            if(y==0)y=-10;
            Pos=new Vector2(x*20f+10f+Lerp(-10f,10f,(float)rng.NextDouble()),y*20f+20f);
            SkyPos=new Vector2(x*20f+10f+Lerp(-30f,30f,(float)rng.NextDouble())-30f*direction,(y+rh+50)*20f+10f);
            Falling=0f;LastFalling=0f;MoveTip=true;
            FallSpeed=1f/Lerp(.2f,1.8f,(float)rng.NextDouble());
            int exclusive=Math.Max(1,60-(int)(Math.Clamp(density,0f,1f)*60f));
            Delay=rng.Next(0,exclusive);

            // SharedPhysics.TraceProjectileAgainstBodyChunks(..., radius .5, layer 1): the standalone
            // creature runtime exposes the same chunk centers/radii, so trace the sky->impact segment
            // and keep the closest hit. The vanilla result applies -2/mass Y velocity and 0..3 stun.
            var rt=RainWorldCreatureRuntime.Active;
            RainWorldBodyChunk hit=null;float hitT=2f;
            if(rt!=null)
            {
                Vector2 a=SkyPos,b=Pos,d=b-a;float dd=d.LengthSquared();
                if(dd>.0001f)foreach(var creature in rt.Creatures)foreach(var ch in creature.Chunks)
                {
                    // TraceProjectileAgainstBodyChunks returns the FIRST intersection along the
                    // sky->impact segment, not the closest point to the chunk centre. Solve the
                    // segment/circle entry time for radius (chunk.rad + projectile radius .5).
                    Vector2 m=a-ch.Pos;float rr=ch.Rad+.5f;
                    float qb=2f*Vector2.Dot(m,d),qc=m.LengthSquared()-rr*rr;
                    float disc=qb*qb-4f*dd*qc;if(disc<0f)continue;
                    float root=MathF.Sqrt(disc),inv=1f/(2f*dd);
                    float t0=(-qb-root)*inv,t1=(-qb+root)*inv;
                    float t=t0>=0f&&t0<=1f?t0:(t1>=0f&&t1<=1f?t1:2f);
                    if(t<hitT){hitT=t;hit=ch;}
                }
            }
            Vector2 collisionPoint=Pos;
            if(hit!=null)
            {
                // SharedPhysics.TraceProjectileAgainstBodyChunks mutates the ref pos before the water
                // test, and also returns the same collisionPoint for the later body-chunk branch.
                collisionPoint=SkyPos+(Pos-SkyPos)*hitT;
                Pos=collisionPoint;
            }

            if(water!=null&&water.PointSubmerged(Pos))
            {
                // BulletDrip.Strike lines 57-60: clamp to FloatWaterLevel-30 and hit the surface
                // BEFORE the collisionResult.chunk branch restores pos to collisionPoint.
                float level=water.DetailedWaterLevel(Pos);
                Pos=new Vector2(Pos.X,level-30f);
                water.WaterfallHitSurface(Pos,0f,1f);
            }

            if(hit!=null)
            {
                Pos=collisionPoint;
                hit.Vel.Y-=2f/Math.Max(.0001f,hit.Mass);
                if(rt!=null)
                {
                    var owner=rt.Creatures.FirstOrDefault(c=>c.Chunks.Contains(hit));
                    if(owner!=null)owner.StunTicks=Math.Max(owner.StunTicks,rng.Next(0,4));
                }
            }
        }
    }

    private void EnsureCeilingTiles(MainForm core)
    {
        LevelDocument doc = core?.Document;
        if (doc == null) return;
        int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);
        // Geometry can change while Preview Mode stays active. Include the preview source revision
        // so the Room.ceilingTiles equivalent is rebuilt immediately after an editor mutation
        // instead of continuing to spawn drips from stale ceiling coordinates.
        int sourceRevision = core.ImGuiGetPreviewSourceRevision();
        string key = (doc.FilePath ?? string.Empty) + "|" + rw + "x" + rh + "|" + doc.WaterLevel + "|rev=" + sourceRevision;
        if (string.Equals(key, ceilingTilesDocument, StringComparison.Ordinal)) return;
        ceilingTilesDocument = key;
        ceilingTiles.Clear();
        // Room..ctor: non-solid tile with a solid immediately above, non-solid below, above water.
        for (int x = 0; x < rw; x++)
        {
            for (int y = 0; y < rh - 1; y++)
            {
                bool here = IsSolid(doc, x, y);
                bool above = IsSolid(doc, x, y + 1);
                bool below = y > 0 && IsSolid(doc, x, y - 1);
                if (!here && above && !below && y > doc.WaterLevel) ceilingTiles.Add(new System.Drawing.Point(x, y));
            }
        }
    }

    private void UpdateCeilingDrips(MainForm core)
    {
        LevelDocument doc = core?.Document;
        if (doc == null) return;
        EnsureCeilingTiles(core);
        float gravity = 1f;
        if (CeilingDrips && ceilingTiles.Count > 0)
        {
            float c = Math.Clamp(CeilingDripsIntensity, 0f, 1f);
            float cycle = Math.Clamp(CycleStartUp, 0f, 1f);
            float inv = InverseLerp(0f, 0.5f, c);
            float spawn = Math.Max((1f - cycle) * inv, (float)Math.Pow(c, 7f)) * 0.05f;
            double threshold = Math.Pow(1.0 - spawn, ceilingTiles.Count);
            // Literal Room.Update condition: Random < gravity && Random > pow(1-spawn, ceilingTiles.Length).
            if (random.NextDouble() < gravity && random.NextDouble() > threshold)
            {
                var tile = ceilingTiles[random.Next(ceilingTiles.Count)];
                float x = tile.X * 20f + 10f + Lerp(-10f, 10f, (float)random.NextDouble());
                float y = tile.Y * 20f + 10f + 9f;
                ceilingDrips.Add(new RuntimeWaterDrip(new Vector2(x, y), random));
            }
        }

        for (int i = ceilingDrips.Count - 1; i >= 0; i--)
        {
            RuntimeWaterDrip d = ceilingDrips[i];
            d.Update(gravity, WaterShinyness(d.Pos, 1f), random);
            int tx = (int)Math.Floor(d.Pos.X / 20f);
            int ty = (int)Math.Floor(d.Pos.Y / 20f);
            bool solid = IsSolid(doc, tx, ty);
            // WaterDrip.Update() destroys below Room.FloatWaterLevel(pos). Use the live preview
            // Water surface so Flood/WaterCycle/flux displacement does not leave ceiling drips
            // visually floating through a moved surface.
            bool underwater = water != null && d.Pos.Y < water.DetailedWaterLevel(d.Pos);
            if (d.Life <= 0f || solid || underwater || d.Pos.Y < -40f) ceilingDrips.RemoveAt(i);
        }
        if (ceilingDrips.Count > 512) ceilingDrips.RemoveRange(0, ceilingDrips.Count - 512);
    }

    // Room.WaterShinyness() literal formula used by WaterDrip.DrawSprites.
    public float WaterShinyness(Vector2 pos,float timeStacker)
    {
        float num=pos.X-pos.Y;
        float cycle=Lerp(lastWaterGlitterCycle,waterGlitterCycle,timeStacker);
        float wave=0.5f+MathF.Sin((-cycle+num/800f)*MathF.PI*2f)*0.5f;
        return MathF.Pow(Math.Clamp(wave,0f,1f),7f);
    }

    private static float InverseLerp(float a, float b, float v) => Math.Clamp((v - a) / (b - a), 0f, 1f);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    internal sealed class RuntimeWaterDrip
    {
        public Vector2 Pos, LastPos, LastLastPos, LastLastLastPos, Vel;
        public float Life = 1f, LastLife = 1f;
        public float RandomLightness, LastRandomLightness;
        public readonly int LifeTime;
        public readonly float Width = 1f;

        public RuntimeWaterDrip(Vector2 pos, Random rng)
        {
            Pos = LastPos = LastLastPos = LastLastLastPos = pos;
            Vel = Vector2.Zero;
            LifeTime = rng.Next(10, 120);
        }

        public void Update(float gravity,float waterShinyness,Random rng)
        {
            LastLastLastPos = LastLastPos;
            LastLastPos = LastPos;
            LastPos = Pos;
            Vel.Y -= 0.9f * gravity;
            LastLife = Life;
            Life -= 1f / LifeTime;
            LastRandomLightness=RandomLightness;
            // WaterDrip.Update(): Lerp(Random.value, 1, WaterShinyness * .5).
            RandomLightness=Lerp((float)rng.NextDouble(),1f,waterShinyness*0.5f);
            Pos += Vel;
        }
    }

    // RoomRain.GenerateShelterTex port, including the blue/magenta water channel.
    // Bitmap rows are stored top-down for System.Drawing, but the algorithm itself works in
    // Rain World's bottom-up tile coordinates and converts only at SetPixel time.
    private void EnsureShelterMask(MainForm core)
    {
        if (core?.Document == null) return;
        LevelDocument doc = core.Document;
        int rev = core.ImGuiGetPreviewSourceRevision();
        int devRev=IntegratedDevToolsRuntime.State?.Revision??int.MinValue;
        if (shelterMask != null && shelterMaskRevision == rev && shelterMaskWaterLevel == doc.WaterLevel && shelterMaskHasWater == doc.HasWater && shelterMaskDevToolsRevision==devRev)
            return;

        DisposeShelterMask();
        int rw=RainWorldRoomSpace.RuntimeWidth(doc),rh=RainWorldRoomSpace.RuntimeHeight(doc);
        rainReach=new int[Math.Max(0,rw)];rainSplashTiles.Clear();
        Bitmap bmp = new Bitmap(Math.Max(1, rw), Math.Max(1, rh), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        for (int x = 0; x < rw; x++)
        {
            bool exposed = true;
            for (int gameY = rh - 1; gameY >= 0; gameY--)
            {
                if (exposed && HasAnySolid(doc, x, gameY))
                {
                    exposed=false;
                    if(gameY<rh-1)rainSplashTiles.Add(new System.Drawing.Point(x,gameY));
                    rainReach[x]=gameY;
                }
                SetUnityPixel(bmp, x, gameY, exposed ? Color.FromArgb(255, 255, 0, 0) : Color.FromArgb(255, 0, 0, 0));
            }
        }

        if (doc.HasWater && doc.WaterLevel >= 0 && doc.WaterLevel < rh)
        {
            for (int x = 0; x < rw; x++)
            {
                if (IsSolid(doc, x, doc.WaterLevel)) continue;
                AddWaterBlue(bmp, x, doc.WaterLevel);
                // Vanilla loop writes the NEXT pixel. Bound it safely at TileHeight-1; the
                // decompiled game relies on its room data never asking SetPixel past the edge.
                for (int y = doc.WaterLevel; y < rh - 1 && y < doc.WaterLevel + 20 && !HasAnySolid(doc, x, y); y++)
                    AddWaterBlue(bmp, x, y + 1);
            }
        }
        else
        {
            for (int x = 0; x < rw; x++)
                if (HasAnySolid(doc, x, 0)) AddWaterBlue(bmp, x, 0);
        }

        shelterMask = bmp;
        shelterMaskRevision = rev;
        shelterMaskWaterLevel = doc.WaterLevel;
        shelterMaskHasWater = doc.HasWater;
        shelterMaskDevToolsRevision = devRev;
    }

    public Bitmap GetShelterMaskCopy()
    {
        return shelterMask == null ? null : (Bitmap)shelterMask.Clone();
    }

    private static void AddWaterBlue(Bitmap bmp, int x, int gameY)
    {
        Color c = GetUnityPixel(bmp, x, gameY);
        SetUnityPixel(bmp, x, gameY, c.R > 127 ? Color.FromArgb(255, 255, 0, 255) : Color.FromArgb(255, 0, 0, 255));
    }

    private static bool IsSolid(LevelDocument doc, int x, int gameY)
    {
        return RainWorldRoomSpace.RuntimeTerrainAt(doc, x, gameY) == 1;
    }

    private static bool HasAnySolid(LevelDocument doc, int x, int gameY)
    {
        // Room.HasAnySolid(): front Room.Tile.Solid OR TerrainManager.ObstructsTile(). The latter is
        // essential for CurvedSlope/SuperSlope/Terrain runtime objects: rainReach/shelter masking
        // must treat their realized obstruction exactly like the game even though it is not baked
        // into the base Room.Tile array. Editor depth layers 2/3 are still never consulted here.
        return RainWorldRoomSpace.RuntimeTerrainAt(doc, x, gameY) == 1 || RainWorldTerrainRuntime.ObstructsTile(doc,x,gameY);
    }

    private static Color GetUnityPixel(Bitmap bmp, int x, int gameY) => bmp.GetPixel(x, bmp.Height - 1 - gameY);
    private static void SetUnityPixel(Bitmap bmp, int x, int gameY, Color c) => bmp.SetPixel(x, bmp.Height - 1 - gameY, c);

    private void DisposeShelterMask()
    {
        try { shelterMask?.Dispose(); } catch { }
        shelterMask = null;
    }

    public void Dispose() => DisposeShelterMask();

    // Direct port of Water.Surface / Water.DefaultSurface state used by Water.DrawSprites.
    // No fake visual primitive is emitted here: RainWorldRuntimeRenderer consumes these points.
    internal sealed class RuntimeWaterSurface
    {
        internal struct WaterPoint
        {
            public Vector2 DefaultPos,LastDefaultPos,Pos,LastPos;
            public float Height,LastHeight,NextHeight;
            public Vector2 DrawPos(float t)=>Vector2.Lerp(LastDefaultPos+LastPos,DefaultPos+Pos,t);
            public Vector2 RoomPos=>DefaultPos+Pos;
        }
        internal sealed class RuntimeSplashParticle
        {
            public Vector2 Pos,LastPos,Vel,LingerPos,LastLingerPos,LingerVel;
            public float Amount,Rad,LastRad,Life=1f,LastLife=1f,LifeTime=60f;
            public bool BrineOwned;
        }
        // Spark.cs / WaterDrip.cs / Watcher.BrineDissolve source state used by
        // LethalWater and Toxic Brine Water. These are real runtime particles, not gizmos.
        internal sealed class RuntimeSparkParticle
        {
            public Vector2 Pos,LastPos,LastLastPos,LastLastLastPos,Vel;
            public float Life=1f,LastLife=1f,Gravity,LifeTime;
            public bool White,BrineOwned;
        }
        internal sealed class RuntimeBrineDripParticle
        {
            public Vector2 Pos,LastPos,LastLastPos,LastLastLastPos,Vel;
            public float Life=1f,LastLife=1f;
            public float RandomLightness,LastRandomLightness;
            public int LifeTime=40;
            public bool MustExitTerrain;
        }
        internal sealed class RuntimeBrineDissolve
        {
            public Vector2 SplashPos;
            public float SplashRad;
            public int Life,StartLife;
        }
        internal sealed class RuntimeExplosionSmokeParticle
        {
            public Vector2 Pos,LastPos,Vel,GetToPos;
            public float Life,LastLife,LifeTime,Rotation,LastRotation,RotVel,Rad;
        }
        // Smoke.Smolder / MeshSmoke.SmokeSegment / Bubble source state. The emitter is kept
        // alive after emission ends until its linked mesh particles have naturally expired, just as
        // Rain World's SmokeSystem particles outlive their PositionedSmokeEmitter owner.
        internal sealed class RuntimeSmolderEmitter
        {
            public RainWorldCreatureInstance Owner;
            public RainWorldBodyChunk Chunk;
            public Vector2 Pos,LastPos;
            public int Life,Counter,CheckPhysObj;
            public bool Emitting=true;
            public readonly System.Collections.Generic.List<RuntimeSmolderSegment> Particles=new();
        }
        internal sealed class RuntimeSmolderSegment
        {
            public RuntimeSmolderEmitter Owner;
            public RuntimeSmolderSegment Next,Prev;
            public Vector2 Pos,LastPos,Vel,LingerPos,LastLingerPos,LingerVel,PrevLingerPos,LastPrevLingerPos,PrevLingerVel;
            public float PrevLingerRad,Life=1f,LastLife=1f,LifeTime;
            public bool Resting=true,TurnOnNextUpdate=true;
            public Vector4 LingerColor;
        }
        internal sealed class RuntimeSmolderBubble
        {
            public Vector2 Pos,LastPos,Vel;
            public float FullSize,Size,LastSize,GrowthSpeed;
            public int Age,Mode; // 0=Free, 1=Trapped, 2=Growing
            public bool InitPop=true,Dead;
        }
        internal sealed class RuntimeBubbleEmitter
        {
            public RainWorldBodyChunk Chunk;
            public float Amount,Decrease;
        }
        internal sealed class RuntimeAirPocketSurface
        {
            public IntegratedDevToolsState.ObjectInstance Source;
            public Vector4 Bounds; // xMin,yMin,xMax,yMax
            public WaterPoint[,] Points=new WaterPoint[0,0];
            public float SurfaceLevel,WaveScale=.2f,SinCounter;
            public int TotalPoints=>Points?.GetLength(0)??0;
            public int PreviousPoint(float x)
            {
                if(TotalPoints<=1)return 0;int i=Math.Clamp((int)MathF.Floor((x-Bounds.X)/TriangleWidth),0,TotalPoints-1);
                while(i>0&&x<Points[i,0].DefaultPos.X+Points[i,0].Pos.X)i--;return i;
            }
            public float CurrentWaterLevel(float x)
            {
                if(TotalPoints==0)return SurfaceLevel;int a=PreviousPoint(x),b=Math.Clamp(a+1,0,TotalPoints-1);
                float x0=Points[a,0].DefaultPos.X+Points[a,0].Pos.X,x1=Points[b,0].DefaultPos.X+Points[b,0].Pos.X;
                float t=MathF.Abs(x1-x0)<.0001f?0f:Math.Clamp((x-x0)/(x1-x0),0f,1f);
                return Lerp(Points[a,0].DefaultPos.Y+Points[a,0].Pos.Y,Points[b,0].DefaultPos.Y+Points[b,0].Pos.Y,t);
            }
        }

        private const float TriangleWidth=20f,LeftMargin=220f,RightMargin=220f,R=.45f;
        private readonly Random random;
        private WaterPoint[,] points;
        private readonly System.Collections.Generic.List<RuntimeAirPocketSurface> airPockets=new();
        private readonly System.Collections.Generic.List<IntegratedDevToolsState.ObjectInstance> cutoffs=new();
        private readonly System.Collections.Generic.List<RuntimeSplashParticle> splashes=new();
        private readonly System.Collections.Generic.List<RuntimeSparkParticle> hazardSparks=new();
        private readonly System.Collections.Generic.List<RuntimeBrineDripParticle> brineDrips=new();
        private readonly System.Collections.Generic.List<RuntimeBrineDissolve> brineDissolves=new();
        private readonly System.Collections.Generic.List<RuntimeExplosionSmokeParticle> explosionSmokes=new();
        private readonly System.Collections.Generic.List<RuntimeSmolderEmitter> smolders=new();
        private readonly System.Collections.Generic.List<RuntimeSmolderBubble> smolderBubbles=new();
        private readonly System.Collections.Generic.List<RuntimeBubbleEmitter> bubbleEmitters=new();
        private float sinCounter,lastFWaterLevel;
        private int hazardTick;
        private int roomWidth,roomHeight,waterLevel,lastStateRevision=int.MinValue;
        private bool waterInFront,forcedBaseWater,brineActiveLastFrame;
        private float appliedGlobalFlood;
        private bool alternateFloodActive;
        public int TotalPoints=>points?.GetLength(0)??0;
        public float OriginalWaterLevel{get;private set;}
        public float FWaterLevel{get;private set;}
        public float LastFWaterLevel=>lastFWaterLevel;
        public bool Inverted{get;private set;}
        public bool WaterIsLethal{get;private set;}
        public bool WaterIsBrine{get;private set;}
        public float WaterSoundVolume{get;private set;}=1f;
        public float BrineAmbientVolume{get;private set;}
        public System.Collections.Generic.IReadOnlyList<RuntimeAirPocketSurface> AirPockets=>airPockets;
        public bool HasWaterCutoffs=>cutoffs.Count>0;
        public System.Collections.Generic.IReadOnlyList<RuntimeSplashParticle> Splashes=>splashes;
        public System.Collections.Generic.IReadOnlyList<RuntimeSparkParticle> HazardSparks=>hazardSparks;
        public System.Collections.Generic.IReadOnlyList<RuntimeBrineDripParticle> BrineDrips=>brineDrips;
        public System.Collections.Generic.IReadOnlyList<RuntimeExplosionSmokeParticle> ExplosionSmokes=>explosionSmokes;
        public System.Collections.Generic.IReadOnlyList<RuntimeSmolderEmitter> Smolders=>smolders;
        public System.Collections.Generic.IReadOnlyList<RuntimeSmolderBubble> SmolderBubbles=>smolderBubbles;

        public RuntimeWaterSurface(LevelDocument doc,Random random,bool forced){this.random=random;Rebuild(doc,forced);}
        public bool Matches(LevelDocument doc,bool forced)
        {
            if(doc==null)return false;int wl=doc.HasWater?doc.WaterLevel:-10;
            return roomWidth==RainWorldRoomSpace.RuntimeWidth(doc)&&roomHeight==RainWorldRoomSpace.RuntimeHeight(doc)&&waterLevel==wl&&waterInFront==doc.WaterInFront&&forcedBaseWater==forced;
        }
        private void Rebuild(LevelDocument doc,bool forced)
        {
            roomWidth=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc));roomHeight=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));forcedBaseWater=forced;
            waterLevel=doc.HasWater?doc.WaterLevel:-10;waterInFront=doc.WaterInFront;
            OriginalWaterLevel=waterLevel*20f+10f;FWaterLevel=lastFWaterLevel=OriginalWaterLevel;
            float width=LeftMargin+roomWidth*20f+RightMargin;int count=(int)(width/TriangleWidth)+1;
            points=new WaterPoint[count,2];for(int i=0;i<count;i++)for(int row=0;row<2;row++){Vector2 q=new(-LeftMargin+(i+(row==0?0f:.5f))*TriangleWidth,OriginalWaterLevel);points[i,row].DefaultPos=points[i,row].LastDefaultPos=q;}
            sinCounter=0;hazardTick=0;airPockets.Clear();cutoffs.Clear();splashes.Clear();hazardSparks.Clear();brineDrips.Clear();brineDissolves.Clear();explosionSmokes.Clear();smolders.Clear();smolderBubbles.Clear();bubbleEmitters.Clear();brineActiveLastFrame=false;lastStateRevision=int.MinValue;
        }
        internal WaterPoint[,] Points=>points;
        public WaterPoint GetPoint(int i,int row)=>points[i,row];
        public int PreviousPoint(float x)=>PreviousPoint(points,x);
        private static int PreviousPoint(WaterPoint[,] pp,float x)
        {
            int n=pp?.GetLength(0)??0;if(n<=1)return 0;int i=Math.Clamp((int)MathF.Floor((x+250f)/TriangleWidth)+2,0,n-1);while(i>0&&x<pp[i,0].DefaultPos.X+pp[i,0].Pos.X)i--;return i;
        }
        public float CurrentWaterLevel(float x)=>CurrentLevel(points,x,FWaterLevel);
        private static float CurrentLevel(WaterPoint[,] pp,float x,float fallback)
        {
            int n=pp?.GetLength(0)??0;if(n==0)return fallback;int a=PreviousPoint(pp,x),b=Math.Clamp(a+1,0,n-1);float x0=pp[a,0].DefaultPos.X+pp[a,0].Pos.X,x1=pp[b,0].DefaultPos.X+pp[b,0].Pos.X;float t=MathF.Abs(x1-x0)<.0001f?0:Math.Clamp((x-x0)/(x1-x0),0,1);return Lerp(pp[a,0].DefaultPos.Y+pp[a,0].Pos.Y,pp[b,0].DefaultPos.Y+pp[b,0].Pos.Y,t);
        }
        public float DetailedWaterLevel(Vector2 pos){var a=SurfaceAt(pos);return a!=null?a.CurrentWaterLevel(pos.X):CurrentWaterLevel(pos.X);}
        public float MultiSurfaceFWaterLevel(Vector2 pos){var a=SurfaceAt(pos);return a!=null?a.SurfaceLevel:TargetMain(pos.X);}
        public bool PointSubmerged(Vector2 pos,float margin=0f){float y=DetailedWaterLevel(pos);return Inverted?pos.Y>y-margin:pos.Y<y+margin;}
        public float Submersion(Vector2 pos,float rad)
        {
            float y=DetailedWaterLevel(pos),d=Math.Max(1f,rad*2f);return Inverted?Math.Clamp(((pos.Y+rad)-y)/d,0f,1f):Math.Clamp((y-(pos.Y-rad))/d,0f,1f);
        }
        // Room.ModifyTileWaterLevels() exact authored waterInt projection for systems that query
        // Room.Tile.DeepWater/WaterSurface instead of the continuous Water surface. WaterCutoff is
        // applied first, then AirPocket overrides it, matching Room.cs ordering.
        public int TileWaterInt(int tx,int ty)
        {
            if(tx<0||tx>=roomWidth||ty<0||ty>=roomHeight)return 0;
            int v=ty<waterLevel?1:(ty==waterLevel?2:0);
            float tileCenterX=tx*20f+10f;
            for(int i=0;i<cutoffs.Count;i++)
            {
                var o=cutoffs[i];Vector2 p=o.Pos,e=p+o.Handle,left=p.X<=e.X?p:e,right=p.X<=e.X?e:p;
                if(tileCenterX<left.X||tileCenterX>right.X||MathF.Abs(right.X-left.X)<.0001f)continue;
                float y=Lerp(left.Y,right.Y,(tileCenterX-left.X)/(right.X-left.X));int cutY=(int)MathF.Floor(y/20f);
                if(ty>=cutY&&v!=0)v=ty==cutY?2:0;
            }
            for(int i=0;i<airPockets.Count;i++)
            {
                var a=airPockets[i];if(tileCenterX<a.Bounds.X||tileCenterX>a.Bounds.Z)continue;float tileCenterY=ty*20f+10f;if(tileCenterY<a.Bounds.Y||tileCenterY>a.Bounds.W)continue;
                int surfY=(int)MathF.Floor((a.Source.Pos.Y+Math.Min(0f,a.Source.Handle.Y)+WF(a.Source,"waterLevel",80f))/20f);v=ty<surfY?1:(ty==surfY?2:0);
            }
            return v;
        }
        private RuntimeAirPocketSurface SurfaceAt(Vector2 pos){for(int i=0;i<airPockets.Count;i++){var a=airPockets[i];if(pos.X>=a.Bounds.X&&pos.X<=a.Bounds.Z&&pos.Y>=a.Bounds.Y&&pos.Y<=a.Bounds.W)return a;}return null;}

        public void Update(LevelDocument doc,MainForm.PreviewRuntimeSettingsBridge s,IntegratedDevToolsState state,RuntimeWaterLevelCycle cycle,RuntimeWaterFluxController flux,bool simulatePhysics,float globalFlood,float floodLerpSpeed,bool rainHit,float globalRainIntensity,float rainCycleScreenShake,float rainCycleMicroShake)
        {
            if(!Matches(doc,forcedBaseWater))Rebuild(doc,forcedBaseWater);SyncObjects(state);
            // Room.ctor sets waterInverted by effect presence; Room.AddWater clears it when
            // defaultWaterLevel > 0. The effect amount is intentionally ignored.
            Inverted=IntegratedDevToolsRuntime.GetEffect("InvertedWater")!=null && waterLevel<=0;
            WaterIsLethal=IntegratedDevToolsRuntime.Amount("LethalWater")>0f;
            SyncLiveBrineEffect();
            float silence=IntegratedDevToolsRuntime.Amount("SilenceWater");
            WaterSoundVolume=silence>0f?1f-silence:1f;
            BrineAmbientVolume=WaterIsBrine?(1f-silence)*.9f:0f;
            float target=OriginalWaterLevel;string danger=s?.DangerType??"";bool flooding=danger.Equals("Flood",StringComparison.OrdinalIgnoreCase)||danger.Equals("FloodAndRain",StringComparison.OrdinalIgnoreCase);
            bool fluxActive=IntegratedDevToolsRuntime.Amount("WaterFluxMaxLevel")>0f;
            bool hasAuthoredWater=doc.HasWater;
            bool roomRainApplies=flooding&&(rainHit||globalFlood>0f||hasAuthoredWater||Inverted||fluxActive);
            appliedGlobalFlood=globalFlood;
            alternateFloodActive=flooding&&(rainHit||globalFlood>0f);
            if(roomRainApplies)
            {
                if(fluxActive)
                {
                    float fluxLevel=flux?.FluxWaterLevel(doc)??target;
                    // RoomRain.FloodLevel lines 74-84. Before rain while global flood is exactly zero,
                    // WaterFlux owns the level directly (no clamp). Once flood is active the normal
                    // surface takes max(flux, original+flood) and clamps to room bounds; inverted water
                    // instead subtracts the positive flood displacement from the flux surface.
                    if(!rainHit&&globalFlood==0f)target=fluxLevel;
                    else
                    {
                        float ceiling=RainWorldRoomSpace.RuntimeHeight(doc)*20f+500f;
                        target=Inverted
                            ?Math.Clamp(fluxLevel-Math.Max(globalFlood,0f),-80f,ceiling)
                            :Math.Clamp(Math.Max(fluxLevel,OriginalWaterLevel+globalFlood),-5000f,ceiling);
                    }
                }
                else
                {
                    IntegratedDevToolsState.ObjectInstance bot=IntegratedDevToolsRuntime.GetFirstObject("WaterCycleBottom"),top=IntegratedDevToolsRuntime.GetFirstObject("WaterCycleTop");
                    if(bot!=null||top!=null)
                    {
                        float baseCycle=Lerp(bot?.Pos.Y??0f,top?.Pos.Y??(RainWorldRoomSpace.RuntimeHeight(doc)*20f),cycle?.WaterHeightFraction??0f);
                        target=baseCycle+globalFlood; // RoomRain.FloodLevel non-Precycle marker branch.
                    }
                    else target=OriginalWaterLevel+globalFlood;
                }
                FWaterLevel=Lerp(FWaterLevel,target,Math.Clamp(floodLerpSpeed,0f,1f));
            }
            else FWaterLevel=OriginalWaterLevel;
            float amp=Lerp(1f,40f,Clamp01(s.WaveAmplitude)),speed=Lerp(-.0333333351f,.0333333351f,Clamp01(s.WaveSpeed)),len=Lerp(50f,750f,Clamp01(s.WaveLength)),rbLen=Lerp(2f,0f,Clamp01(s.SecondWaveLength)),rbAmp=Clamp01(s.SecondWaveAmplitude),visc=Clamp01(s.WaterViscosity);
            // Water.Update() applies WaterViscosity and surface displacement to every physical
            // BodyChunk BEFORE Surface.Update(). The creature runtime already owns each chunk's
            // ordinary waterFriction/buoyancy; this is the separate Water-object interaction.
            if(simulatePhysics)
            {
                hazardTick++;
                SpawnRandomBottomBubble(doc);
                ApplyCreatureWaterHazards(doc);
                UpdateHazardParticles(doc);
                UpdateExplosionSmokes(doc);
                UpdateSmolders(doc,visc);
                if(WaterIsBrine)SpawnSurfaceFizz(doc,4);
                UpdateBrineDissolves(doc);
                ApplyBodyInteractions(visc);
                UpdateBubbleEmitters();
                UpdateSmolderBubbles(doc,visc);
                UpdateSplashes(doc);
            }

            // Water.Surface.Update is VISUAL water simulation in Rain World and keeps running even
            // when REX's optional creature/body-water physics is disabled. Keeping it outside the
            // preview physics toggle restores real waves, rain/rumble upset and AirPocket gradients
            // instead of replacing the surface with a stack of flat bands.
            if(roomRainApplies)GeneralUpsetSurface(InvLerp(0f,.5f,globalRainIntensity)*4f,visc);
            float sourceRumble=Math.Clamp(s?.RumbleIntensity??1f,0f,1f);
            string sourceDanger=s?.DangerType??string.Empty;
            bool sourceRainRumble=!sourceDanger.Equals("None",StringComparison.OrdinalIgnoreCase)&&!sourceDanger.Equals("Blizzard",StringComparison.OrdinalIgnoreCase);
            UpdateSurface(points,amp,speed,len,rbLen,rbAmp,visc,TargetMain,doc,sinCounter,sourceRainRumble,rainCycleScreenShake,rainCycleMicroShake,sourceRumble);
            foreach(var a in airPockets)
            {
                float def=a.Source.Pos.Y+Math.Min(0f,a.Source.Handle.Y)+WF(a.Source,"waterLevel",80f);
                a.SurfaceLevel=def;if(alternateFloodActive&&WB(a.Source,"flood",true))a.SurfaceLevel+=appliedGlobalFlood*.5f;
                UpdateSurface(a.Points,amp*.2f,speed,len,rbLen,rbAmp,visc,_=>a.SurfaceLevel,doc,a.SinCounter,sourceRainRumble,rainCycleScreenShake,rainCycleMicroShake,sourceRumble);
                a.SinCounter-=speed*MathF.Pow(1f-visc,2f);
            }
            sinCounter-=speed*MathF.Pow(1f-visc,2f);
            // Water.cs writes lastFWaterLevel only after every Surface.Update().
            lastFWaterLevel=FWaterLevel;
        }


        private Vector2 RandomUnit()
        {
            float a=(float)random.NextDouble()*MathF.PI*2f;
            return new Vector2(MathF.Cos(a),MathF.Sin(a));
        }

        private void SpawnSpark(Vector2 pos,Vector2 vel,bool white,int standardLife,int exceptionalLife,bool brineOwned=false)
        {
            Vector2 n=vel.LengthSquared()>.000001f?Vector2.Normalize(vel):Vector2.Zero;
            var p=new RuntimeSparkParticle
            {
                LastPos=pos,LastLastPos=pos,LastLastLastPos=pos,Vel=vel,
                Pos=pos+n*(30f*(float)random.NextDouble()),
                Gravity=Lerp(.4f,.9f,(float)random.NextDouble()),White=white,BrineOwned=brineOwned
            };
            p.LifeTime=random.Next(0,Math.Max(1,standardLife));
            if(random.NextDouble()<.1)p.LifeTime=random.Next(Math.Max(0,standardLife),Math.Max(standardLife+1,exceptionalLife));
            hazardSparks.Add(p);
        }

        private void SpawnBrineDrip(Vector2 pos,Vector2 vel)
        {
            brineDrips.Add(new RuntimeBrineDripParticle{Pos=pos,LastPos=pos,LastLastPos=pos,LastLastLastPos=pos,Vel=vel,LifeTime=random.Next(10,120),MustExitTerrain=true});
        }

        private void SpawnExplosionSmoke(Vector2 pos,Vector2 vel,float size)
        {
            Vector2 dir=vel.LengthSquared()>.000001f?Vector2.Normalize(vel):Vector2.Zero;
            var p=new RuntimeExplosionSmokeParticle
            {
                Life=size,LastLife=size,LastPos=pos,Vel=vel,
                GetToPos=pos+new Vector2(Lerp(-50f,50f,(float)random.NextDouble()),Lerp(-100f,400f,(float)random.NextDouble())),
                Pos=pos+dir*(60f*(float)random.NextDouble()),
                Rad=Lerp(.6f,1.5f,(float)random.NextDouble())*size,
                Rotation=(float)random.NextDouble()*360f,
                RotVel=Lerp(-6f,6f,(float)random.NextDouble()),
                LifeTime=Lerp(170f,400f,(float)random.NextDouble())
            };
            p.LastRotation=p.Rotation;explosionSmokes.Add(p);
        }

        private void SpawnSmolder(RainWorldCreatureInstance owner,RainWorldBodyChunk chunk)
        {
            if(chunk==null)return;
            smolders.Add(new RuntimeSmolderEmitter
            {
                Owner=owner,Chunk=chunk,Pos=chunk.Pos,LastPos=chunk.Pos,Life=random.Next(400,600)
            });
        }

        private static int WaterTerrainAt(LevelDocument doc,int tx,int ty)
        {
            int w=Math.Max(1,RainWorldRoomSpace.RuntimeWidth(doc)),h=Math.Max(1,RainWorldRoomSpace.RuntimeHeight(doc));
            tx=Math.Clamp(tx,0,w-1);ty=Math.Clamp(ty,0,h-1);
            return RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty);
        }

        private static float SmolderInvLerp(float a,float b,float v)
            => MathF.Abs(b-a)<.000001f?0f:Math.Clamp((v-a)/(b-a),0f,1f);
        private static float SmolderLerpMap(float v,float a,float b,float x,float y,float exp=1f)
        {
            float t=SmolderInvLerp(a,b,v);if(exp!=1f)t=MathF.Pow(t,exp);return Lerp(x,y,t);
        }
        private static Vector2 SmolderClampMagnitude(Vector2 v,float max)
        {
            float m=v.Length();return m>max&&m>.000001f?v*(max/m):v;
        }
        private static Vector2 SmolderDir(Vector2 a,Vector2 b)
        {
            Vector2 d=b-a;float m=d.Length();return m>.000001f?d/m:Vector2.Zero;
        }
        private static Vector2 SmolderClosestPoint(Vector2 a,Vector2 b,Vector2 p)
        {
            Vector2 d=b-a;float ds=d.LengthSquared();if(ds<.000001f)return a;return a+d*Math.Clamp(Vector2.Dot(p-a,d)/ds,0f,1f);
        }
        private static float SmolderDistanceToLine(Vector2 p,Vector2 a,Vector2 b)
        {
            Vector2 d=b-a;float m=d.Length();if(m<.000001f)return Vector2.Distance(p,a);return (d.X*(a.Y-p.Y)-(a.X-p.X)*d.Y)/m;
        }
        private static float SmolderNoise(float x,float y)
        {
            int x0=(int)MathF.Floor(x),y0=(int)MathF.Floor(y);float tx=x-x0,ty=y-y0,sx=tx*tx*(3f-2f*tx),sy=ty*ty*(3f-2f*ty);
            float H(int xx,int yy){uint h=unchecked((uint)(xx*374761393+yy*668265263));h=(h^(h>>13))*1274126177u;return (h&0xFFFFFF)/16777215f;}
            float a=Lerp(H(x0,y0),H(x0+1,y0),sx),b=Lerp(H(x0,y0+1),H(x0+1,y0+1),sx);return Lerp(a,b,sy);
        }
        private Vector2 SmolderPerlinWind(Vector2 p)
        {
            // SmokeSystem.PerlinWind exact coordinates/amplitude. System.Numerics has no Unity
            // Mathf.PerlinNoise, so the standalone runtime uses the same deterministic smooth-value
            // noise adapter already used by the Vulture smoke port, including room.game.clock.
            float clock=hazardTick/25.3439998626709f;
            float n1=SmolderNoise(23413f+p.X/41.5f,521f-p.Y/41.5f+clock);
            float n2=SmolderNoise(2341.235107421875f-p.X/41.5f,88712.109375f+p.Y/41.5f+clock);
            return new Vector2(.17f*n1-.075f,.17f*n2-.075f);
        }
        private static int SmolderTerrainProximity(LevelDocument doc,Vector2 p,int cap=6)
        {
            int tx=(int)MathF.Floor(p.X/20f),ty=(int)MathF.Floor(p.Y/20f);
            if(WaterTerrainAt(doc,tx,ty)==1)return 0;
            for(int r=1;r<=cap;r++)for(int x=-r;x<=r;x++)for(int y=-r;y<=r;y++)
                if((Math.Abs(x)==r||Math.Abs(y)==r)&&WaterTerrainAt(doc,tx+x,ty+y)==1)return r;
            return cap;
        }
        private void SmolderWindAndDrag(LevelDocument doc,ref Vector2 v,Vector2 p)
        {
            v*=SmolderLerpMap(v.Length(),5f,20f,.97f,.4f,.2f);
            v.Y+=.02f;v+=SmolderPerlinWind(p);
            int prox=SmolderTerrainProximity(doc,p,6);if(prox>=3)return;
            Vector2 away=Vector2.Zero;
            (int x,int y)[] dirs={(1,0),(1,1),(0,1),(-1,1),(-1,0),(-1,-1),(0,-1),(1,-1)};
            foreach(var d in dirs)if(SmolderTerrainProximity(doc,p+new Vector2(d.x*20f,d.y*20f),6)>prox)away+=new Vector2(d.x,d.y);
            away=SmolderClampMagnitude(away,1f);v+=away*.015f;
        }
        private bool SmolderViewed(LevelDocument doc,Vector2 p)
        {
            if(doc?.Cameras==null||doc.Cameras.Count==0)return true;
            for(int i=0;i<doc.Cameras.Count;i++)
            {
                Vector2 c=RainWorldRoomSpace.RuntimeCameraOrigin(doc,i);
                // Room.ViewedByAnyCamera(point,300): expanded screen rectangle. Rain World cameras
                // are 1366x768 in the standalone preview contract.
                if(p.X>=c.X-300f&&p.X<=c.X+1366f+300f&&p.Y>=c.Y-300f&&p.Y<=c.Y+768f+300f)return true;
            }
            return false;
        }
        private void SpawnWaterBubble(Vector2 pos,Vector2 vel,bool bottomBubble=false)
        {
            smolderBubbles.Add(new RuntimeSmolderBubble
            {
                Pos=pos,LastPos=pos,Vel=vel,FullSize=Lerp(.5f,1.5f,(float)random.NextDouble()),
                GrowthSpeed=1f/Lerp(5f,120f,(float)random.NextDouble()),Mode=bottomBubble?2:0,InitPop=!bottomBubble
            });
        }
        private void SpawnSmolderBubble(Vector2 pos,Vector2 vel)=>SpawnWaterBubble(pos,vel,false);

        // Water.Update() tries one terrain-bottom bubble every 40 Hz tick before physical-object
        // interactions. The inverted branch intentionally keeps the source's unusual TileHeight*20
        // integer range; Room.GetTile then applies its ordinary out-of-bounds edge behavior.
        private void SpawnRandomBottomBubble(LevelDocument doc)
        {
            int x=random.Next(0,Math.Max(1,roomWidth));
            int y;
            if(Inverted)
            {
                int lo=waterLevel,hi=roomHeight*20;if(hi<=lo)return;y=random.Next(lo,hi);
            }
            else
            {
                if(waterLevel<=0)return;y=random.Next(0,waterLevel);
            }
            if(WaterTerrainAt(doc,x,y)!=0||WaterTerrainAt(doc,x,y-1)!=1)return;
            SpawnWaterBubble(new Vector2(x*20f+10f+Lerp(-10f,10f,(float)random.NextDouble()),y*20f),Vector2.Zero,true);
        }

        private void UpdateBubbleEmitters()
        {
            for(int i=bubbleEmitters.Count-1;i>=0;i--)
            {
                var e=bubbleEmitters[i];
                // Water.Update removes an exhausted emitter before calling BubbleEmitter.Update.
                if(e.Amount<=0f||e.Chunk==null){bubbleEmitters.RemoveAt(i);continue;}
                e.Amount-=e.Decrease;
                if((float)random.NextDouble()*40f<e.Amount)
                {
                    Vector2 n=RandomUnit();
                    SpawnWaterBubble(e.Chunk.Pos+n*((float)random.NextDouble()*e.Chunk.Rad),e.Chunk.Vel,false);
                }
                // MMF VoidSea path in BubbleEmitter.Update immediately terminates the emitter.
                if(IntegratedDevToolsRuntime.Amount("VoidSea")>0f)e.Amount=0f;
            }
        }
        private void SmolderAddParticle(LevelDocument doc,RuntimeSmolderEmitter e,Vector2 pos,Vector2 force,float lifeTime)
        {
            if(!e.Emitting)return;
            if(PointSubmerged(pos))
            {
                if(random.NextDouble()<.1)SpawnSmolderBubble(pos,force);
                e.Life--;return;
            }
            bool connect=e.Counter<2;e.Counter=0;
            if(e.Particles.Count>0&&Vector2.DistanceSquared(pos,e.Particles[e.Particles.Count-1].Pos)<9f)return;
            if(!SmolderViewed(doc,pos))return;
            Vector2 r1=RandomUnit(),r2=RandomUnit();
            var p=new RuntimeSmolderSegment
            {
                Owner=e,Pos=pos,LastPos=pos,Vel=force,LifeTime=lifeTime,
                LingerPos=pos+r1,LastLingerPos=pos+r1,LingerVel=force,
                PrevLingerPos=pos+r2,LastPrevLingerPos=pos+r2,PrevLingerVel=force
            };
            p.Life=p.LastLife=SmolderInvLerp(0f,60f,e.Life);
            e.Particles.Add(p);
            if(connect&&e.Particles.Count>2)
            {
                p.Next=e.Particles[e.Particles.Count-2];p.Next.Prev=p;
            }
        }
        private void SmolderPhysicalObjectWind(RuntimeSmolderEmitter e)
        {
            var rt=RainWorldCreatureRuntime.Active;if(rt==null||e.Particles.Count==0||rt.Creatures.Count==0)return;
            e.CheckPhysObj++;var obj=rt.Creatures[e.CheckPhysObj%rt.Creatures.Count];if(obj==null||obj==e.Owner||obj.Chunks.Count==0)return;
            bool moving=obj.Chunks.Any(ch=>Vector2.DistanceSquared(ch.Pos,ch.LastPos)>=1f);if(!moving)return;
            float fac=Math.Min(rt.Creatures.Count,16);
            foreach(var ch in obj.Chunks)
            {
                float speed=Vector2.Distance(ch.LastPos,ch.Pos);
                float range=ch.Rad*(1f+SmolderInvLerp(1f,250f,MathF.Pow(speed,1.5f)))+20f+60f*ch.Mass;
                foreach(var p in e.Particles)
                {
                    if(p.Resting||Vector2.DistanceSquared(obj.MainChunk.Pos,p.Pos)>MathF.Pow(range*2f+speed,2f))continue;
                    Vector2 closest=SmolderClosestPoint(ch.LastPos,ch.Pos,p.Pos);float dist=Vector2.Distance(p.Pos,closest);if(dist>=range*2f)continue;
                    float f2=SmolderLerpMap(MathF.Abs(SmolderDistanceToLine(p.Pos,ch.LastPos,ch.Pos)),ch.Rad,range*2f,1f,-.5f,.3f)
                        *MathF.Pow(SmolderInvLerp(ch.Rad,range*2f,dist),.3f);
                    p.Vel+=SmolderClampMagnitude((ch.Pos-ch.LastPos)*(fac*f2*MathF.Pow(speed,.85f))/140f,5f);
                    if(f2<0f)p.Vel+=SmolderClampMagnitude(SmolderDir(p.Pos,closest)*(MathF.Abs(f2)*fac*MathF.Pow(speed,.75f))/30f,5f);
                }
            }
        }
        private void UpdateSmolderSegment(LevelDocument doc,RuntimeSmolderSegment p)
        {
            p.LastPrevLingerPos=p.PrevLingerPos;p.LastLife=p.Life;p.LastLingerPos=p.LingerPos;
            if(p.Resting)
            {
                if(p.TurnOnNextUpdate){p.Resting=false;p.TurnOnNextUpdate=false;}else return;
            }
            p.LastPos=p.Pos;p.Pos+=p.Vel;p.Life=Math.Max(0f,p.Life-1f/Math.Max(.0001f,p.LifeTime));
            SmolderWindAndDrag(doc,ref p.Vel,p.Pos);
            int tx=(int)MathF.Floor(p.Pos.X/20f),ty=(int)MathF.Floor(p.Pos.Y/20f),lx=(int)MathF.Floor(p.LastPos.X/20f),ly=(int)MathF.Floor(p.LastPos.Y/20f);
            if(WaterTerrainAt(doc,tx,ty)==1&&WaterTerrainAt(doc,lx,ly)!=1&&ExplosionSmokeTerrainCollision(doc,p.LastPos,p.Pos,out Vector2 hit,out Vector2 n))
            {
                p.Pos=hit;if(n.X<0)p.Vel.X=MathF.Abs(p.Vel.X)*.4f;else if(n.X>0)p.Vel.X=-MathF.Abs(p.Vel.X)*.4f;else if(n.Y<0)p.Vel.Y=MathF.Abs(p.Vel.Y)*.4f;else if(n.Y>0)p.Vel.Y=-MathF.Abs(p.Vel.Y)*.4f;p.Life-=.02f;
            }
            if(p.Next!=null&&!p.Next.Resting)p.LingerVel=p.Next.Vel;
            else
            {
                p.Next=null;p.LingerPos+=p.LingerVel;if(PointSubmerged(p.LingerPos))p.LingerPos.Y=DetailedWaterLevel(p.LingerPos);SmolderWindAndDrag(doc,ref p.LingerVel,p.LingerPos);
            }
            if(p.Prev!=null&&!p.Prev.Resting)p.PrevLingerVel=p.Prev.Vel;
            else
            {
                p.Prev=null;p.PrevLingerPos+=p.PrevLingerVel;if(PointSubmerged(p.PrevLingerPos))p.PrevLingerPos.Y=DetailedWaterLevel(p.PrevLingerPos);SmolderWindAndDrag(doc,ref p.PrevLingerVel,p.PrevLingerPos);
            }
            // SmolderSegment.Update executes this after MeshSmoke.SmokeSegment.Update.
            p.Vel.Y+=.2f*SmolderInvLerp(.9f,1f,p.Life);
            if(p.Life<=0f&&p.LastLife<=0f){p.Resting=true;p.TurnOnNextUpdate=false;}
        }
        private void UpdateSmolderBubbles(LevelDocument doc,float viscosity)
        {
            for(int i=smolderBubbles.Count-1;i>=0;i--)
            {
                var b=smolderBubbles[i];b.LastSize=b.Size;if(b.Dead){smolderBubbles.RemoveAt(i);continue;}b.Vel*=.8f;
                if(b.Mode==2)
                {
                    b.Vel=Vector2.Zero;
                    if(b.Size<1f&&random.NextDouble()>.0125)
                    {
                        b.Size=Math.Clamp(b.Size+b.GrowthSpeed,0f,1f);
                        b.Pos.Y+=b.FullSize*b.GrowthSpeed*10f;
                    }
                    else if(random.NextDouble()<.05)b.Mode=0;
                }
                else if(b.Mode==1)
                {
                    b.Vel.X+=Lerp(-.2f,.2f,(float)random.NextDouble());float side=random.NextDouble()<.5?-1f:1f;
                    if(WaterTerrainAt(doc,(int)MathF.Floor((b.Pos.X+20f*side)/20f),(int)MathF.Floor((b.Pos.Y+10f)/20f))!=1)b.Vel.X+=side;
                    int tx=(int)MathF.Floor(b.Pos.X/20f),ty=(int)MathF.Floor(b.Pos.Y/20f);float midY=ty*20f+10f;b.Pos.Y=Inverted?midY-9f:midY+9f;
                    if(WaterTerrainAt(doc,tx,(int)MathF.Floor((b.Pos.Y+20f)/20f))!=1)b.Mode=0;
                    b.Size-=b.GrowthSpeed;if(b.Size<=0f)b.Dead=true;
                }
                else
                {
                    if(b.Size==0f&&b.InitPop){b.Size=1f;b.InitPop=false;}
                    float deg=180f*(float)random.NextDouble()-90f,rad=deg*MathF.PI/180f;Vector2 drift=new(MathF.Sin(rad),MathF.Cos(rad));drift*=((float)random.NextDouble()*1.2f*(1f-viscosity));
                    b.Vel+=Inverted?-drift:drift;b.Age++;if(b.Age>600f-570f*viscosity)b.Dead=true;
                    int tx=(int)MathF.Floor(b.Pos.X/20f),ty=(int)MathF.Floor(b.Pos.Y/20f),lx=(int)MathF.Floor(b.LastPos.X/20f),ly=(int)MathF.Floor(b.LastPos.Y/20f);
                    if(WaterTerrainAt(doc,tx,ty)==1)
                    {
                        if(WaterTerrainAt(doc,lx,ly)!=1)
                        {
                            if(ty==ly+1){b.Mode=1;b.Vel.Y=0;b.Pos.Y=ty*20f+10f-11f;}
                            else if(tx!=lx)b.Pos.X=lx*20f+10f+(b.Pos.X<b.LastPos.X?-10f:10f);
                        }else b.Dead=true;
                    }
                }
                if(!PointSubmerged(b.Pos,10f))
                {
                    if(b.Size==0f)b.Dead=true;else b.Size=0f;
                }
                if(b.Dead){smolderBubbles.RemoveAt(i);continue;}b.LastPos=b.Pos;b.Pos+=b.Vel;
            }
        }
        private void UpdateSmolders(LevelDocument doc,float viscosity)
        {
            var rt=RainWorldCreatureRuntime.Active;
            for(int ei=smolders.Count-1;ei>=0;ei--)
            {
                var e=smolders[ei];
                if(e.Emitting)
                {
                    bool ownerAlive=e.Owner==null||rt?.Creatures.Contains(e.Owner)==true;
                    if(!ownerAlive||e.Chunk==null)e.Emitting=false;
                    else
                    {
                        e.Pos=e.Chunk.Pos;e.Counter++;
                        for(int pi=e.Particles.Count-1;pi>=0;pi--)if(e.Particles[pi].Resting&&!e.Particles[pi].TurnOnNextUpdate)e.Particles.RemoveAt(pi);
                        SmolderPhysicalObjectWind(e);
                        e.LastPos=e.Pos;
                        float a=(float)random.NextDouble()*MathF.PI*2f;Vector2 tiny=new Vector2(MathF.Cos(a),MathF.Sin(a))*((float)random.NextDouble()*.01f);
                        SmolderAddParticle(doc,e,e.Pos,tiny,Lerp(100f,200f,(float)random.NextDouble()));
                        e.Life--;if(e.Life<1)e.Emitting=false;
                    }
                }
                for(int pi=e.Particles.Count-1;pi>=0;pi--)UpdateSmolderSegment(doc,e.Particles[pi]);
                for(int pi=e.Particles.Count-1;pi>=0;pi--)if(e.Particles[pi].Resting&&!e.Particles[pi].TurnOnNextUpdate)
                {
                    var p=e.Particles[pi];if(p.Next!=null&&p.Next.Prev==p)p.Next.Prev=null;if(p.Prev!=null&&p.Prev.Next==p)p.Prev.Next=null;e.Particles.RemoveAt(pi);
                }
                if(!e.Emitting&&e.Particles.Count==0)smolders.RemoveAt(ei);
            }
        }

        public void SpawnBrineDissolve(Vector2 pos,float rad,float mass)
        {
            int life=Math.Min((int)(mass*120f),120);
            if(life<=0)return;
            brineDissolves.Add(new RuntimeBrineDissolve{SplashPos=pos,SplashRad=rad,Life=life,StartLife=life});
        }

        private static string TopCreatureAncestor(RainWorldCreatureTemplateInfo template)
        {
            if(template==null)return string.Empty;
            string top=template.Type??string.Empty;
            var seen=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cur=template;
            while(cur!=null&&!string.IsNullOrWhiteSpace(cur.Ancestor)&&seen.Add(cur.Type??string.Empty))
            {
                top=cur.Ancestor;
                cur=RainWorldCreatureCatalog.Get(cur.Ancestor);
            }
            return top;
        }

        private void ApplyCreatureWaterHazards(LevelDocument doc)
        {
            var rt=RainWorldCreatureRuntime.Active;if(rt==null)return;
            foreach(var c in rt.Creatures)
            {
                if(c==null||c.Chunks.Count==0)continue;
                float sub=0f;foreach(var ch in c.Chunks)sub+=Submersion(ch.Pos,ch.Rad);sub/=c.Chunks.Count;
                var main=c.MainChunk;if(main==null)continue;

                // Creature.BrineWaterInteraction() is intentionally first in Creature.Update().
                if(WaterIsBrine&&sub>.2f)
                {
                    main.Vel.Y=-20f;
                    if(!c.Dead)
                    {
                        c.Dead=true;
                        SpawnBrineDissolve(main.Pos,main.Rad,main.Mass);
                    }
                }

                string top=TopCreatureAncestor(c.Template),fam=c.Template?.Family??string.Empty,typ=c.Template?.Type??string.Empty;
                bool lavaImmune=top.Equals("Overseer",StringComparison.OrdinalIgnoreCase)||typ.Equals("Overseer",StringComparison.OrdinalIgnoreCase)||c.HRGuard!=null;
                if(WaterIsLethal&&sub>.1f&&!lavaImmune)
                {
                    if(sub>.2f)
                    {
                        if(!c.Dead)
                        {
                            // AbstractCreature.RealizeInRoom state switch: these top ancestors create
                            // CreatureState-derived, non-HealthState states. All other generic branches
                            // in the source create HealthState (Player is handled separately).
                            bool noHealth=top.Equals("Fly",StringComparison.OrdinalIgnoreCase)||top.Equals("Leech",StringComparison.OrdinalIgnoreCase)||top.Equals("Spider",StringComparison.OrdinalIgnoreCase)||top.Equals("GarbageWorm",StringComparison.OrdinalIgnoreCase)||top.Equals("VultureGrub",StringComparison.OrdinalIgnoreCase)||top.Equals("Frog",StringComparison.OrdinalIgnoreCase)||typ.Equals("Frog",StringComparison.OrdinalIgnoreCase);
                            bool player=top.Equals("Slugcat",StringComparison.OrdinalIgnoreCase)||fam.Equals("Slugcat",StringComparison.OrdinalIgnoreCase)||typ.Equals("Slugcat",StringComparison.OrdinalIgnoreCase);
                            if(player||noHealth)c.Dead=true;
                            else {c.LethalWaterHealth-=.2f;if(c.LethalWaterHealth<=0f)c.Dead=true;}
                        }
                        if(c.LavaContactCount==0){main.Vel.Y=35f;SpawnSmolder(c,c.Chunks[0]);}
                        else if(c.LavaContactCount==1)main.Vel.Y=20f;
                        else if(c.LavaContactCount==2)main.Vel.Y=15f;
                        else if(c.LavaContactCount==3){main.Vel.Y=5f;SpawnSmolder(c,c.Chunks[0]);}
                        bool playerForCap=top.Equals("Slugcat",StringComparison.OrdinalIgnoreCase)||fam.Equals("Slugcat",StringComparison.OrdinalIgnoreCase);
                        int cap=playerForCap?400:30;
                        if(c.LavaContactCount<cap)
                        {
                            c.LavaContactCount++;
                            SpawnExplosionSmoke(main.Pos,RandomUnit()*(5f*(float)random.NextDouble()),1f);
                        }
                        if(!c.LavaContact)
                        {
                            if(c.LavaContactCount<=3)
                            {
                                int count=14+(3-c.LavaContactCount)*5;
                                for(int i=0;i<count;i++){Vector2 n=RandomUnit();SpawnSpark(main.Pos+n*((float)random.NextDouble()*40f),n*Lerp(4f,30f,(float)random.NextDouble()),true,8,24);}
                            }
                            c.LavaContact=true;c.LavaContactCount++;
                        }
                    }
                    else if(c.LavaContactCount==0){c.LavaContactCount++;SpawnSmolder(c,c.Chunks[0]);c.LavaContact=true;}
                }
                else c.LavaContact=false;
            }
        }

        public void SyncLiveBrineEffect()
        {
            WaterIsBrine=IntegratedDevToolsRuntime.Amount("Toxic Brine Water")>0f;
            // RVE's DevTools effects can be removed live without reconstructing Room.Water.
            // Vanilla Water caches WaterIsBrine in its constructor, but the editor must tear down
            // preview-only brine objects immediately when the effect is deleted/zeroed.
            if(brineActiveLastFrame&&!WaterIsBrine)ClearBrineTransientEffects();
            brineActiveLastFrame=WaterIsBrine;
        }

        private void ClearBrineTransientEffects()
        {
            // Only remove particles/emitters that originate from Toxic Brine. Do not clear
            // ordinary Water bubbles, WaterViscosity BubbleEmitters, LethalWater smoke/sparks,
            // or generic water-entry splashes.
            for(int i=hazardSparks.Count-1;i>=0;i--)if(hazardSparks[i].BrineOwned)hazardSparks.RemoveAt(i);
            brineDrips.Clear();
            brineDissolves.Clear();
            for(int i=splashes.Count-1;i>=0;i--)if(splashes[i].BrineOwned)splashes.RemoveAt(i);
            RuntimeObjectLog.Write("EFFECT-CLEANUP","Toxic Brine Water","RuntimeWaterSurface","Water/particles","removed live brine fizz + drips + dissolves + brine-owned splashes; vanilla base-water bubbles preserved");
        }

        private void SpawnSurfaceFizz(LevelDocument doc,int amount)
        {
            if(doc?.Cameras==null||doc.Cameras.Count==0)return;
            Vector2 cam=RainWorldRoomSpace.RuntimeCameraOrigin(doc,0);
            if((waterLevel+1)*20f<cam.Y||waterLevel*20f>cam.Y+768f)return;
            for(int i=0;i<amount;i++)
            {
                float x=cam.X+random.Next(0,1366);
                Vector2 pos=new(x,CurrentWaterLevel(x));
                int tx=(int)MathF.Floor(pos.X/20f),ty=(int)MathF.Floor(pos.Y/20f);
                if(pos.X>0f&&pos.X<roomWidth*20f&&WaterTerrainAt(doc,tx,ty)==1)break;
                Vector2 vel=(Vector2.UnitY*2f+RandomUnit())*(.5f+3f*(float)random.NextDouble());
                SpawnSpark(pos,vel,false,10,15,true);
            }
        }

        private static bool SegmentRectEntry(Vector2 from,Vector2 to,float left,float bottom,float right,float top,out Vector2 hit,out Vector2 normal)
        {
            hit=to;normal=Vector2.Zero;Vector2 d=to-from;float t0=0f,t1=1f;Vector2 n0=Vector2.Zero;
            bool Clip(float p,float q,Vector2 n)
            {
                if(MathF.Abs(p)<.000001f)return q>=0f;float r=q/p;
                if(p<0f){if(r>t1)return false;if(r>t0){t0=r;n0=n;}}else{if(r<t0)return false;if(r<t1)t1=r;}return true;
            }
            if(!Clip(-d.X,from.X-left,new Vector2(-1,0))||!Clip(d.X,right-from.X,new Vector2(1,0))||!Clip(-d.Y,from.Y-bottom,new Vector2(0,-1))||!Clip(d.Y,top-from.Y,new Vector2(0,1)))return false;
            hit=from+d*t0;normal=n0;return true;
        }

        private bool ExplosionSmokeTerrainCollision(LevelDocument doc,Vector2 from,Vector2 to,out Vector2 hit,out Vector2 normal)
        {
            hit=to;normal=Vector2.Zero;float dist=Vector2.Distance(from,to);int steps=Math.Max(1,(int)MathF.Ceiling(dist/2f));int tx=0,ty=0;bool found=false;
            for(int k=1;k<=steps;k++)
            {
                Vector2 p=Vector2.Lerp(from,to,k/(float)steps);int x=(int)MathF.Floor(p.X/20f),y=(int)MathF.Floor(p.Y/20f);
                if(WaterTerrainAt(doc,x,y)==1){tx=x;ty=y;found=true;break;}
            }
            if(!found)return false;
            float l=tx*20f-2f,b=ty*20f-2f,r=(tx+1)*20f+2f,t=(ty+1)*20f+2f;
            return SegmentRectEntry(from,to,l,b,r,t,out hit,out normal);
        }

        private void UpdateExplosionSmokes(LevelDocument doc)
        {
            for(int i=explosionSmokes.Count-1;i>=0;i--)
            {
                var p=explosionSmokes[i];p.Vel*=.9f;Vector2 go=p.GetToPos-p.Pos;if(go.LengthSquared()>.000001f)p.Vel+=Vector2.Normalize(go)*((float)random.NextDouble()*.04f);
                p.LastRotation=p.Rotation;p.Rotation+=p.RotVel*p.Vel.Length();p.LastLife=p.Life;p.Life-=1f/Math.Max(.0001f,p.LifeTime);
                int tx=(int)MathF.Floor(p.Pos.X/20f),ty=(int)MathF.Floor(p.Pos.Y/20f),lx=(int)MathF.Floor(p.LastPos.X/20f),ly=(int)MathF.Floor(p.LastPos.Y/20f);
                if(WaterTerrainAt(doc,tx,ty)==1&&WaterTerrainAt(doc,lx,ly)!=1&&ExplosionSmokeTerrainCollision(doc,p.LastPos,p.Pos,out Vector2 hit,out Vector2 n))
                {
                    p.Pos=hit;if(n.X<0)p.Vel.X=MathF.Abs(p.Vel.X);else if(n.X>0)p.Vel.X=-MathF.Abs(p.Vel.X);else if(n.Y<0)p.Vel.Y=MathF.Abs(p.Vel.Y);else if(n.Y>0)p.Vel.Y=-MathF.Abs(p.Vel.Y);
                }
                if(p.LastLife<=0f){explosionSmokes.RemoveAt(i);continue;}
                p.LastPos=p.Pos;p.Pos+=p.Vel;
            }
        }

        private void UpdateHazardParticles(LevelDocument doc)
        {
            for(int i=hazardSparks.Count-1;i>=0;i--)
            {
                var p=hazardSparks[i];p.LastLastLastPos=p.LastLastPos;p.LastLastPos=p.LastPos;p.LastLife=p.Life;p.Vel.Y-=p.Gravity;
                p.Life-=p.LifeTime==0?float.PositiveInfinity:1f/p.LifeTime;
                int tx=(int)MathF.Floor(p.Pos.X/20f),ty=(int)MathF.Floor(p.Pos.Y/20f);
                if(WaterTerrainAt(doc,tx,ty)==1)
                {
                    int ay=(int)MathF.Floor((p.Pos.Y+20f)/20f);
                    if(p.Vel.Y<0f&&WaterTerrainAt(doc,tx,ay)!=1)
                    {
                        p.Pos.Y=ty*20f+20f;p.Vel.Y*=-.5f;if(MathF.Abs(p.Vel.Y)<3f)p.Life-=1f/3f;
                    }
                    else {hazardSparks.RemoveAt(i);continue;}
                }
                if(p.Life<=0f){hazardSparks.RemoveAt(i);continue;}
                p.LastPos=p.Pos;p.Pos+=p.Vel;
            }
            for(int i=brineDrips.Count-1;i>=0;i--)
            {
                var p=brineDrips[i];p.LastLastLastPos=p.LastLastPos;p.LastLastPos=p.LastPos;p.Vel.Y-=.9f;p.LastLife=p.Life;p.Life-=1f/p.LifeTime;
                int tx=(int)MathF.Floor(p.Pos.X/20f),ty=(int)MathF.Floor(p.Pos.Y/20f);bool solid=WaterTerrainAt(doc,tx,ty)==1;
                if(p.LastLife<=0f||p.Pos.Y<DetailedWaterLevel(p.Pos)||solid&&!p.MustExitTerrain){brineDrips.RemoveAt(i);continue;}
                if(p.MustExitTerrain&&!solid)p.MustExitTerrain=false;
                p.LastRandomLightness=p.RandomLightness;
                float shine=MathF.Pow(.5f+.5f*MathF.Sin((hazardTick/60f+(p.Pos.X-p.Pos.Y)/800f)*MathF.PI*2f),7f);
                p.RandomLightness=Lerp((float)random.NextDouble(),1f,shine*.5f);
                p.LastPos=p.Pos;p.Pos+=p.Vel;
            }
        }

        private void UpdateBrineDissolves(LevelDocument doc)
        {
            for(int i=brineDissolves.Count-1;i>=0;i--)
            {
                var d=brineDissolves[i];if(d.Life<=0){brineDissolves.RemoveAt(i);continue;}
                float progress=1f-d.Life/(float)Math.Max(1,d.StartLife),finalRad=d.SplashRad*2f*progress;
                float x=d.SplashPos.X+(((float)random.NextDouble()*2f-1f)*finalRad*4f)*progress;
                Vector2 pos=new(x,DetailedWaterLevel(new Vector2(x,d.SplashPos.Y)));
                Vector2 dir=new(((float)random.NextDouble()*2f-1f)*.25f,1f);if(dir.LengthSquared()>.0001f)dir=Vector2.Normalize(dir);
                dir*=1f+finalRad*(1f-MathF.Abs(progress-.5f)*2f);
                SpawnBrineDrip(pos,dir*1.3f+RandomUnit());
                SpawnSplash(pos,dir,20f,d.SplashRad+finalRad,true);
                d.Life--;
            }
        }

        private void ApplyBodyInteractions(float viscosity)
        {
            var runtime=RainWorldCreatureRuntime.Active;if(runtime==null)return;int splashGenerated=0;
            foreach(var creature in runtime.Creatures)
            {
                if(creature==null)continue;
                foreach(var ch in creature.Chunks)
                {
                    if(ch==null)continue;
                    float sub=Submersion(ch.Pos,ch.Rad);ch.Submersion=sub;
                    if(viscosity>0f&&sub>0f)
                    {
                        if(sub<1f)
                        {
                            ch.Vel.X*=1f-.75f*viscosity;
                            ch.Vel.Y*=ch.Vel.Y>0f?1f-.075f*viscosity:1f-.15f*viscosity;
                        }
                        else
                        {
                            ch.Vel.X*=1f-.225f*viscosity;
                            ch.Vel.Y*=ch.Vel.Y>0f?1f-.1f*viscosity:1f-.15f*viscosity;
                        }
                    }

                    var pocket=SurfaceAt(ch.Pos);WaterPoint[,] pp=pocket?.Points??points;
                    if(pp==null||pp.GetLength(0)<2)continue;
                    float level=CurrentLevel(pp,ch.Pos.X,pocket?.SurfaceLevel??FWaterLevel);
                    bool crossed=(ch.Vel.Y<-3f&&ch.LastPos.Y>level&&ch.Pos.Y<=level)||(ch.Vel.Y>3f&&ch.LastPos.Y<level&&ch.Pos.Y>=level);
                    if(crossed)
                    {
                        float massMix=Lerp(ch.Mass,1f,.3f);
                        float f=Lerp(ch.Vel.Y*ch.Rad*massMix/3f,10f,.5f);
                        if(MathF.Abs(f)>MathF.Abs(ch.Vel.Y))f=ch.Vel.Y;
                        if(ch.SplashStop==0)
                        {
                            ch.SplashStop=10;int ix=PreviousPoint(pp,ch.Pos.X);ix=Math.Clamp(ix,0,pp.GetLength(0)-2);
                            float x0=pp[ix,0].DefaultPos.X+pp[ix,0].Pos.X,x1=pp[ix+1,0].DefaultPos.X+pp[ix+1,0].Pos.X;
                            if(MathF.Abs(x1-ch.Pos.X)<MathF.Abs(x0-ch.Pos.X))ix++;
                            pp[ix,0].Height+=f*.5f*(1f-viscosity);
                            if(ix>0)pp[ix-1,0].Height+=f/6f*(1f-viscosity);
                            if(ix<pp.GetLength(0)-1)pp[ix+1,0].Height+=f/6f*(1f-viscosity);
                        }
                        // Water.Update(): the counter gates entry to the small-splash/bubble block,
                        // but the loop itself is intentionally NOT clamped to ten. num2 can exceed ten
                        // inside the block; only subsequent chunks see the >=10 gate.
                        if(MathF.Abs(f)>5f){SpawnSplash(new Vector2(ch.Pos.X,level+(f>0?20f:-20f)),new Vector2(ch.Vel.X*.5f,LerpMap(MathF.Abs(f),10f,40f,4f,14f)),LerpMap(MathF.Abs(ch.Vel.Y)*ch.Rad*ch.Mass,4f,300f,7f,90f),ch.Rad);splashGenerated++;}
                        if(splashGenerated<10)
                        {
                            int extras=(int)MathF.Abs(f*(f<0?.25f:.55f));
                            for(int si=0;si<extras;si++){Vector2 sp=new(ch.Pos.X+Lerp(-ch.Rad,ch.Rad,(float)random.NextDouble()),level+5f);Vector2 sv=new(ch.Vel.X,0);sv+=DegToVec(Lerp(-45f,45f,(float)random.NextDouble()))*((float)random.NextDouble()*(MathF.Abs(ch.Vel.Y)*(f>0?.4f:.3f)+10f));SpawnSplash(sp,sv,LerpMap(MathF.Abs(ch.Vel.Y)*ch.Rad*ch.Mass,7f,200f,2f,10f),ch.Rad);splashGenerated++;}
                            if(ch.Vel.Y<0f&&bubbleEmitters.Count<10)
                            {
                                float amount=Math.Clamp((1f+ch.Vel.Length())*Lerp(MathF.Abs(f),5f,.75f)*.2f,3f,25f);
                                bubbleEmitters.Add(new RuntimeBubbleEmitter{Chunk=ch,Amount=amount,Decrease=.4f});
                                int bc=(int)MathF.Abs(f*.75f);
                                for(int bi=0;bi<bc;bi++)
                                {
                                    Vector2 bp=new(ch.Pos.X+Lerp(-ch.Rad,ch.Rad,(float)random.NextDouble()),level-5f);
                                    Vector2 bv=DegToVec(135f+90f*(float)random.NextDouble())*((float)random.NextDouble()*(MathF.Abs(f*1.5f)+10f));
                                    SpawnWaterBubble(bp,bv,false);splashGenerated++;
                                }
                            }
                        }
                    }
                    else if(ch.Pos.Y-ch.Rad<level&&ch.Pos.Y+ch.Rad>level)
                    {
                        int a=PreviousPoint(pp,ch.Pos.X),b=Math.Clamp(a+1,0,pp.GetLength(0)-1);
                        pp[a,0].Height-=ch.Vel.X*ch.Rad*.03f*(1f-viscosity);
                        pp[b,0].Height+=ch.Vel.X*ch.Rad*.03f*(1f-viscosity);
                        if(MathF.Abs(ch.Vel.Y)>2f)
                        {
                            float d=ch.Vel.Y*ch.Rad*.01f*(1f-viscosity);pp[a,0].Height+=d;pp[b,0].Height+=d;
                        }
                    }
                }
            }
        }

        public void SpawnSplash(Vector2 pos,Vector2 vel,float amount,float initRad,bool brineOwned=false)
        {
            Vector2 n=vel.LengthSquared()>.0001f?Vector2.Normalize(vel):Vector2.UnitY;var p=new RuntimeSplashParticle{Pos=pos+initRad*n,LastPos=pos,LingerPos=new Vector2(pos.X,DetailedWaterLevel(pos)-30f-initRad),LastLingerPos=new Vector2(pos.X,DetailedWaterLevel(pos)-30f-initRad),Vel=vel,Amount=amount,Rad=initRad,LastRad=0,Life=1,LastLife=1,LifeTime=60,BrineOwned=brineOwned};splashes.Add(p);
        }
        private void UpdateSplashes(LevelDocument doc)
        {
            for(int i=splashes.Count-1;i>=0;i--)
            {
                var p=splashes[i];p.LastPos=p.Pos;p.Pos+=p.Vel;p.LastLife=p.Life;p.Life-=1f/Math.Max(1f,p.LifeTime);p.Vel*=.97f;p.Vel.Y-=.9f;p.LastRad=p.Rad;p.Rad+=InvLerp(1f,20f,p.Vel.Length());if(p.Rad<p.Amount)p.Rad=Lerp(p.Rad,p.Amount,.1f);if(p.Rad>p.Amount*1.5f)p.Life-=.05f;if(p.Rad>p.Amount*2f)p.Rad=p.Amount*2f;
                int tx=(int)MathF.Floor(p.Pos.X/20f),ty=(int)MathF.Floor(p.Pos.Y/20f),ltx=(int)MathF.Floor(p.LastPos.X/20f),lty=(int)MathF.Floor(p.LastPos.Y/20f);if(WaterTerrainAt(doc,tx,ty)==1&&WaterTerrainAt(doc,ltx,lty)!=1){Vector2 d=p.Pos-p.LastPos;p.Pos=p.LastPos;if(MathF.Abs(d.X)>MathF.Abs(d.Y))p.Vel.X*=-.4f;else p.Vel.Y*=-.4f;p.Life-=.02f;}
                p.LastLingerPos=p.LingerPos;p.LingerPos+=p.LingerVel;float floor=DetailedWaterLevel(p.LingerPos)-20f;if(floor>p.LingerPos.Y)p.LingerPos.Y=floor;p.LingerVel.Y-=.9f;Vector2 lp=p.LingerPos-p.Pos;if(lp.LengthSquared()<p.Rad*p.Rad){Vector2 n=lp.LengthSquared()>.0001f?Vector2.Normalize(lp):Vector2.UnitY;p.LingerPos=p.Pos+n*p.Rad;}
                if(PointSubmerged(p.Pos)){p.Life-=.06f;WaterfallHitSurface(p.Pos,10f,InvLerp(-2f,-8f,p.Vel.Y));p.Vel.Y=MathF.Abs(p.Vel.Y)*.4f;}else p.Vel.Y-=.9f;
                if(p.LastLife<0f||p.Life<-.05f)splashes.RemoveAt(i);
            }
        }
        private static float InvLerp(float a,float b,float x)=>MathF.Abs(b-a)<.0001f?0f:Math.Clamp((x-a)/(b-a),0f,1f);
        private static float LerpMap(float x,float a,float b,float c,float d)=>Lerp(c,d,InvLerp(a,b,x));

        private void SyncObjects(IntegratedDevToolsState state)
        {
            if(state==null){cutoffs.Clear();airPockets.Clear();lastStateRevision=int.MinValue;return;}if(lastStateRevision==state.Revision)return;lastStateRevision=state.Revision;cutoffs.Clear();var src=new System.Collections.Generic.List<IntegratedDevToolsState.ObjectInstance>();foreach(var o in state.Objects){if(o==null)continue;if(o.Type.Equals("WaterCutoff",StringComparison.OrdinalIgnoreCase))cutoffs.Add(o);else if(o.Type.Equals("AirPocket",StringComparison.OrdinalIgnoreCase))src.Add(o);}
            airPockets.Clear();foreach(var o in src){Vector2 mn=Vector2.Min(o.Pos,o.Pos+o.Handle),mx=Vector2.Max(o.Pos,o.Pos+o.Handle);var a=new RuntimeAirPocketSurface{Source=o,Bounds=new Vector4(mn.X,mn.Y,mx.X,mx.Y)};int n=Math.Max(2,(int)((mx.X-mn.X)/TriangleWidth)+1);a.Points=new WaterPoint[n,2];float sy=o.Pos.Y+Math.Min(0,o.Handle.Y)+WF(o,"waterLevel",80f);a.SurfaceLevel=sy;for(int i=0;i<n;i++)for(int row=0;row<2;row++){Vector2 q=new(mn.X+(i+(row==0?0:.5f))*TriangleWidth,OriginalWaterLevel);a.Points[i,row].DefaultPos=a.Points[i,row].LastDefaultPos=q;}airPockets.Add(a);}
        }
        private float TargetMain(float x)
        {
            float a=FWaterLevel;for(int i=0;i<cutoffs.Count;i++){var o=cutoffs[i];Vector2 p=o.Pos,e=p+o.Handle;float den=e.X-p.X;if(MathF.Abs(den)<.0001f)continue;float t=(x-p.X)/den;if(t>=0&&t<=1){float b=Lerp(p.Y,e.Y,t);if(alternateFloodActive)b+=appliedGlobalFlood*1.5f;a=Math.Min(a,b);}}return a;
        }
        private void GeneralUpsetSurface(float intensity,float viscosity)
        {
            if(intensity<=0f)return;Upset(points,intensity,viscosity);for(int i=0;i<airPockets.Count;i++)Upset(airPockets[i].Points,intensity,viscosity);
        }
        private void Upset(WaterPoint[,] pp,float intensity,float viscosity)
        {
            int n=pp?.GetLength(0)??0;if(n<=0)return;int i=random.Next(0,n);ref WaterPoint p=ref pp[i,0];p.Pos+=DegToVec((float)random.NextDouble()*360f)*(2f*intensity*MathF.Pow(1f-viscosity,5f));p.Height+=Lerp(-1f,1f,(float)random.NextDouble())*4f*intensity*(1f-viscosity);
        }
        private void UpdateSurface(WaterPoint[,] pp,float amp,float speed,float waveLen,float rbLen,float rbAmp,float visc,Func<float,float> target,LevelDocument doc,float phaseCounter,bool rainRumble,float screenShake,float microScreenShake,float rumbleIntensity)
        {
            int count=pp?.GetLength(0)??0;if(count<2)return;float r2=R*R,sum=0;
            for(int i=0;i<count;i++)
            {
                ref WaterPoint p0=ref pp[i,0];if(i==0)p0.NextHeight=(2*p0.Height+(R-1)*p0.LastHeight+2*r2*(pp[i+1,0].Height-p0.Height))/(1+R);else if(i==count-1)p0.NextHeight=(2*p0.Height+(R-1)*p0.LastHeight+2*r2*(pp[i-1,0].Height-p0.Height))/(1+R);else{p0.NextHeight=r2*(pp[i-1,0].Height+pp[i+1,0].Height)+2*(1-r2)*p0.Height-p0.LastHeight;if(IsSolidAtWorld(doc,p0.DefaultPos+new Vector2(0,p0.Height)))p0.NextHeight*=(waterInFront ? .95f : .75f);}
                p0.NextHeight+=Lerp(-amp,amp,(float)random.NextDouble())*.005f*(1-visc);p0.NextHeight*=.99f*(.1f*(1-visc)+.9f);if(rainRumble)p0.NextHeight+=Lerp(-1f,1f,(float)random.NextDouble())*screenShake*rumbleIntensity*(1f-visc);sum+=p0.Height;
                for(int row=0;row<2;row++){ref WaterPoint p=ref pp[i,row];float phase=-i*TriangleWidth/Math.Max(.001f,waveLen);p.LastPos=p.Pos;p.LastDefaultPos=p.DefaultPos;float sm=p.Height*3f,div=3;for(int n=-1;n<2;n+=2){int n1=i+n,n2=i+n*2;if(n2>0&&n2<count&&MathF.Abs(p.Height-pp[n1,row].Height)>MathF.Abs(p.Height-pp[n2,row].Height)){sm+=pp[n1,row].Height;div++;}}p.Pos=new Vector2(0,sm/div);p.Pos+=DegToVec((phase+phaseCounter*(row==1?1:-1))*360f)*amp;if(rainRumble)p.Pos+=DegToVec((float)random.NextDouble()*360f)*(microScreenShake*4f*rumbleIntensity*MathF.Pow(1f-visc,3f));p.Pos+=DegToVec((phase+phaseCounter*(row==1?-1:1))*360f*rbLen)*(amp*rbAmp*MathF.Pow(1-visc,3));p.DefaultPos.Y=target(p.DefaultPos.X+p.Pos.X);}
            }
            float mean=sum/(count*1.5f);for(int i=0;i<count;i++){ref WaterPoint p=ref pp[i,0];p.LastHeight=p.Height;float a=p.NextHeight-mean;if(i>0&&i<count-1)a=Lerp(a,Lerp(pp[i-1,0].NextHeight,pp[i+1,0].NextHeight,.5f),.01f);p.Height=Math.Clamp(a,-40,40);}
        }
        public void WaterfallHitSurface(Vector2 center,float width,float flow){var a=SurfaceAt(center);if(a!=null)Disturb(a.Points,center.X-width*.5f,center.X+width*.5f,flow,true);else Disturb(points,center.X-width*.5f,center.X+width*.5f,flow,true);}
        public void DrainAffectSurface(Vector2 center,float width,float flow){var a=SurfaceAt(center);if(a!=null)Disturb(a.Points,center.X-width*.5f,center.X+width*.5f,flow,false);else Disturb(points,center.X-width*.5f,center.X+width*.5f,flow,false);}
        private void Disturb(WaterPoint[,] pp,float left,float right,float flow,bool fall)
        {
            int n=pp?.GetLength(0)??0;if(n<2)return;int a=PreviousPoint(pp,left),b=Math.Clamp(PreviousPoint(pp,right)+1,0,n-1);float visc=Clamp01(IntegratedDevToolsRuntime.Amount("WaterViscosity"));for(int i=a;i<=b;i++)if(random.NextDouble()<flow){ref WaterPoint p=ref pp[i,0];if(fall)p.Height+=(1-visc)*1.9f*Lerp(-1,.5f,(float)random.NextDouble())*(i==a||i==b?-1:1)*Lerp(.6f,1,flow);else p.Height-=(1-visc)*1.6f*Lerp(.5f,1.5f,(float)random.NextDouble())*(i==a||i==b ? .5f : 1f)*flow;p.Pos+=DegToVec((float)random.NextDouble()*360f)*(5*MathF.Pow(1-visc,5)*(fall?1:flow));}
        }
        public void Explosion(Vector2 pos,float rad,float frc){var a=SurfaceAt(pos);WaterPoint[,] pp=a?.Points??points;int n=pp?.GetLength(0)??0;float visc=Clamp01(IntegratedDevToolsRuntime.Amount("WaterViscosity"));for(int i=0;i<n;i++){Vector2 rp=pp[i,0].RoomPos;float d=Vector2.Distance(rp,pos);if(d>=rad)continue;float q=Math.Clamp((rad-d)/Math.Max(.001f,rad),0,1);if(q>.8f)q*=-2;float f=q*frc;pp[i,0].Height+=f*(pos.Y>CurrentLevel(pp,pos.X,FWaterLevel)?-1:1)*(float)random.NextDouble()*(1f-visc);pp[i,0].Pos+=DegToVec((float)random.NextDouble())*f;}}
        private static bool IsSolidAtWorld(LevelDocument doc,Vector2 w){int x=(int)MathF.Floor(w.X/20),y=(int)MathF.Floor(w.Y/20);return WaterTerrainAt(doc,x,y)==1;}
        private static string WS(IntegratedDevToolsState.ObjectInstance o,string n,string d=""){var def=VanillaPlacedObjectManifest.Get(o.Type);var f=def?.Fields?.FirstOrDefault(x=>x.Name.Equals(n,StringComparison.OrdinalIgnoreCase));if(f==null)return d;var t=(o.RawData??"").Split('~');return f.Index<t.Length&&!string.IsNullOrEmpty(t[f.Index])?t[f.Index]:d;}
        private static float WF(IntegratedDevToolsState.ObjectInstance o,string n,float d=0)=>float.TryParse(WS(o,n,""),System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out var v)?v:d;
        private static bool WB(IntegratedDevToolsState.ObjectInstance o,string n,bool d=false){string v=WS(o,n,d?"Y":"N");return v.Equals("Y",StringComparison.OrdinalIgnoreCase)||v.Equals("Yes",StringComparison.OrdinalIgnoreCase)||v.Equals("true",StringComparison.OrdinalIgnoreCase)||v=="1";}
        private static Vector2 DegToVec(float deg){float r=deg*MathF.PI/180;return new(MathF.Sin(r),MathF.Cos(r));}
        private static float Lerp(float a,float b,float t)=>a+(b-a)*t;private static float Clamp01(float v)=>Math.Clamp(v,0,1);
    }
}
