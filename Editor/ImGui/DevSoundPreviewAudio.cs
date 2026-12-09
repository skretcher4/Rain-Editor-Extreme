using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NAudio.Vorbis;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

/// <summary>
/// Editor-only live preview for Rain World's RoomSettings ambient sounds.
/// Audio stays file-backed and is only opened while the Sound page Play button is active.
/// Spatial gain/pan and Doppler follow AmbientSoundPlayer.cs from the supplied Assembly-CSharp.
/// </summary>
internal sealed class DevSoundPreviewAudio : IDisposable
{
    private sealed class LoopingWaveStream : WaveStream
    {
        private readonly WaveStream source;
        public LoopingWaveStream(WaveStream source) => this.source=source;
        public override WaveFormat WaveFormat=>source.WaveFormat;
        public override long Length=>source.Length;
        public override long Position { get=>source.Position; set=>source.Position=value; }

        public override int Read(byte[] buffer,int offset,int count)
        {
            int total=0;
            while(total<count)
            {
                int read=source.Read(buffer,offset+total,count-total);
                if(read<=0)
                {
                    if(source.Length<=0)break;
                    source.Position=0;
                    read=source.Read(buffer,offset+total,count-total);
                    if(read<=0)break;
                }
                total+=read;
            }
            return total;
        }
    }

    /// <summary>
    /// Unity AudioSource.panStereo behaves as a stereo balance. NAudio's PanningSampleProvider
    /// requires mono input, so keep the original stereo image and attenuate only the far channel.
    /// </summary>
    private sealed class StereoBalanceSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider source;
        private float pan;
        public StereoBalanceSampleProvider(ISampleProvider source)
        {
            if(source.WaveFormat.Channels!=2)throw new ArgumentException("Stereo input required.",nameof(source));
            this.source=source;
        }
        public WaveFormat WaveFormat=>source.WaveFormat;
        public float Pan { get=>pan; set=>pan=Math.Clamp(value,-1f,1f); }
        public int Read(float[] buffer,int offset,int count)
        {
            int read=source.Read(buffer,offset,count);
            float left=pan>0f?1f-pan:1f;
            float right=pan<0f?1f+pan:1f;
            int end=offset+read;
            for(int i=offset;i+1<end;i+=2){buffer[i]*=left;buffer[i+1]*=right;}
            return read;
        }
    }

    /// <summary>
    /// Rain World applies Unity's AudioLowPassFilter to every AmbientSoundPlayer while the
    /// VirtualMicrophone listener is submerged. Keep the same cutoff curve here:
    /// Lerp(22000 Hz, 1500 Hz, sqrt(underWater)).
    /// </summary>
    private sealed class RainWorldLowPassSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider source;
        private readonly float[] x1,x2,y1,y2;
        private float b0,b1,b2,a1,a2;
        private bool enabled;

        public RainWorldLowPassSampleProvider(ISampleProvider source)
        {
            this.source=source??throw new ArgumentNullException(nameof(source));
            int channels=Math.Max(1,source.WaveFormat.Channels);
            x1=new float[channels];x2=new float[channels];y1=new float[channels];y2=new float[channels];
        }

        public WaveFormat WaveFormat=>source.WaveFormat;

        private void ResetState()
        {
            Array.Clear(x1,0,x1.Length);Array.Clear(x2,0,x2.Length);Array.Clear(y1,0,y1.Length);Array.Clear(y2,0,y2.Length);
        }

        public void SetUnderWater(float effect)
        {
            effect=Math.Clamp(effect,0f,1f);
            if(effect<=0f)
            {
                if(enabled)ResetState();
                enabled=false;
                return;
            }
            if(!enabled){enabled=true;ResetState();}

            // AmbientSoundPlayer.SetLowPassCutOff(float) from Rain World 1.11.8.
            float cutoff=22000f+(1500f-22000f)*MathF.Sqrt(effect);
            float sampleRate=Math.Max(1,WaveFormat.SampleRate);
            cutoff=Math.Clamp(cutoff,20f,sampleRate*.49f);

            // Unity AudioLowPassFilter's default resonance Q is 1.0. RBJ biquad LPF keeps
            // the same cutoff/Q behavior while remaining file-backed in the editor preview.
            const float q=1f;
            float omega=2f*MathF.PI*cutoff/sampleRate;
            float cos=MathF.Cos(omega),sin=MathF.Sin(omega);
            float alpha=sin/(2f*q);
            float a0=1f+alpha;
            b0=((1f-cos)*.5f)/a0;
            b1=(1f-cos)/a0;
            b2=b0;
            a1=(-2f*cos)/a0;
            a2=(1f-alpha)/a0;
        }

        public int Read(float[] buffer,int offset,int count)
        {
            int read=source.Read(buffer,offset,count);
            if(!enabled)return read;
            int channels=Math.Max(1,WaveFormat.Channels);
            for(int n=0;n<read;n++)
            {
                int ch=n%channels,idx=offset+n;
                float x=buffer[idx];
                float y=b0*x+b1*x1[ch]+b2*x2[ch]-a1*y1[ch]-a2*y2[ch];
                x2[ch]=x1[ch];x1[ch]=x;y2[ch]=y1[ch];y1[ch]=y;buffer[idx]=y;
            }
            return read;
        }
    }

    private sealed class Voice : IDisposable
    {
        public IntegratedDevToolsState.SoundInstance Sound { get; private set; }
        public readonly string FilePath;
        private readonly WaveStream reader;
        private readonly LoopingWaveStream loop;
        private readonly IWavePlayer output;
        private readonly SmbPitchShiftingSampleProvider pitch;
        private readonly StereoBalanceSampleProvider balance;
        private readonly RainWorldLowPassSampleProvider lowPass;
        private readonly VolumeSampleProvider volume;
        private float dopplerElapsed,lastDopplerDist,lastDopplerReturn=1f;
        private bool dopplerInitialized;

        public Voice(IntegratedDevToolsState.SoundInstance sound,string filePath)
        {
            Sound=sound;FilePath=filePath;
            string ext=Path.GetExtension(filePath);
            reader=OpenReader(filePath,ext);
            loop=new LoopingWaveStream(reader);
            ISampleProvider sample=loop.ToSampleProvider();
            if(sample.WaveFormat.Channels==1)sample=new MonoToStereoSampleProvider(sample);
            else if(sample.WaveFormat.Channels!=2)throw new NotSupportedException($"Ambient preview supports mono/stereo audio, got {sample.WaveFormat.Channels} channels.");
            pitch=new SmbPitchShiftingSampleProvider(sample);
            balance=new StereoBalanceSampleProvider(pitch);
            lowPass=new RainWorldLowPassSampleProvider(balance);
            volume=new VolumeSampleProvider(lowPass){Volume=0f};
            // Modern Windows path first. WasapiOut shared mode can transparently adapt the
            // source sample rate to the user's current mix format; WaveOut/DirectSound remain
            // fallbacks for machines/drivers where WASAPI cannot be initialized.
            output=OpenOutput(new SampleToWaveProvider16(volume));
        }


        private static WaveStream OpenReader(string filePath,string ext)
        {
            if(ext.Equals(".ogg",StringComparison.OrdinalIgnoreCase))return new VorbisWaveReader(filePath);
            try{return new AudioFileReader(filePath);}
            catch(Exception first)
            {
                // Media Foundation is a useful Windows fallback for unusual WAV/MP3 encodings.
                try{return new MediaFoundationReader(filePath);}
                catch(Exception second){throw new AggregateException("No audio decoder could open "+Path.GetFileName(filePath),first,second);}
            }
        }

        private static IWavePlayer OpenOutput(IWaveProvider provider)
        {
            var errors=new List<Exception>();
            foreach(Func<IWavePlayer> factory in new Func<IWavePlayer>[]
            {
                ()=>new WasapiOut(AudioClientShareMode.Shared,true,100),
                ()=>new WaveOutEvent{DesiredLatency=100,NumberOfBuffers=3},
                ()=>new DirectSoundOut(100)
            })
            {
                IWavePlayer player=null;
                try
                {
                    player=factory();player.Init(provider);player.Play();return player;
                }
                catch(Exception ex)
                {
                    errors.Add(ex);try{player?.Dispose();}catch{}
                }
            }
            throw new AggregateException("WASAPI, WaveOut and DirectSound all failed to initialize.",errors);
        }

        public void Rebind(IntegratedDevToolsState.SoundInstance sound)
        {
            if(sound!=null)Sound=sound;
        }

        private static float Clamp01(float v)=>Math.Clamp(v,0f,1f);
        private static float SpotTaperRad(IntegratedDevToolsState.SoundInstance s)
        {
            float rad=Math.Max(0f,s.RadHandle.Length());
            return rad+(rad*2f+1000f)*Math.Clamp(s.Taper,0f,1f);
        }
        private static float InverseLerp(float a,float b,float v)
        {
            if(MathF.Abs(b-a)<.000001f)return 0f;
            return Clamp01((v-a)/(b-a));
        }
        private static float DirectionalDopplerCoordinate(Vector2 listener,Vector2 dir)
        {
            if(dir.LengthSquared()<.000001f)dir=new Vector2(0f,-1f);
            else dir=Vector2.Normalize(dir);
            // AmbientSoundPlayer:
            // RotateAroundOrigo(listener, VecToDeg(new Vector2(direction.x, -direction.y))).y
            float angle=MathF.Atan2(dir.X,-dir.Y);
            float theta=-angle;
            float sn=MathF.Sin(theta),cs=MathF.Cos(theta);
            return sn*listener.X+cs*listener.Y;
        }

        private float DopplerPitch(Vector2 listener,float dt)
        {
            if(!(Sound.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase)||Sound.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))||Sound.DopplerFac<=0f)
            {
                dopplerElapsed=0f;dopplerInitialized=false;lastDopplerReturn=1f;return 1f;
            }
            float dist=Sound.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase)
                ? DirectionalDopplerCoordinate(listener,Sound.Direction)
                : Vector2.Distance(Sound.Pos,listener);
            if(!dopplerInitialized){dopplerInitialized=true;lastDopplerDist=dist;lastDopplerReturn=1f;dopplerElapsed=0f;return 1f;}
            dopplerElapsed+=Math.Max(0f,dt);
            if(dopplerElapsed>.05f)
            {
                float elapsed=dopplerElapsed;dopplerElapsed=0f;
                float speed=(lastDopplerDist-dist)/Math.Max(.0001f,elapsed);
                lastDopplerDist=dist;
                lastDopplerReturn=Math.Clamp(1f+speed/4000f*Math.Clamp(Sound.DopplerFac,0f,1f),.1f,2f);
            }
            return lastDopplerReturn;
        }

        public void Update(Vector2 listener,float dt,float underWater)
        {
            float spatial=1f,pan=0f;
            if(Sound.Type.Equals("Directional",StringComparison.OrdinalIgnoreCase))
            {
                Vector2 d=Sound.Direction.LengthSquared()<.000001f?new Vector2(0f,-1f):Vector2.Normalize(Sound.Direction);
                pan=Math.Clamp(d.X,-1f,1f);
            }
            else if(Sound.Type.Equals("Spot",StringComparison.OrdinalIgnoreCase))
            {
                float rad=Math.Max(0f,Sound.RadHandle.Length());
                float taperRad=SpotTaperRad(Sound);
                float distance=Vector2.Distance(Sound.Pos,listener);
                // Mathf.InverseLerp(TaperRad, rad, distance)
                spatial=InverseLerp(taperRad,rad,distance);
                // Custom.LerpMap(listener.x, pos.x-TaperRad, pos.x+TaperRad, 1, -1)
                float xT=InverseLerp(Sound.Pos.X-taperRad,Sound.Pos.X+taperRad,listener.X);
                pan=1f-2f*xT;
            }
            float doppler=DopplerPitch(listener,dt);
            volume.Volume=Math.Clamp(Math.Clamp(Sound.Volume,0f,1f)*spatial,0f,1f);
            balance.Pan=Math.Clamp(pan,-1f,1f);
            pitch.PitchFactor=Math.Clamp(Math.Max(.01f,Sound.Pitch)*doppler,.01f,4f);
            lowPass.SetUnderWater(underWater);
        }

        public void Dispose()
        {
            try{output?.Stop();}catch{}
            try{output?.Dispose();}catch{}
            try{loop?.Dispose();}catch{}
            try{reader?.Dispose();}catch{}
        }
    }

    private static string ShortFailure(Exception ex)
    {
        if(ex==null)return string.Empty;
        Exception leaf=ex;
        while(leaf is AggregateException ag&&ag.InnerExceptions.Count>0)leaf=ag.InnerExceptions[0];
        string text=(leaf.GetType().Name+": "+leaf.Message).Replace("\r"," ").Replace("\n"," ").Trim();
        return text.Length>180?text[..180]+"...":text;
    }

    private readonly Dictionary<long,Voice> voices=new();
    private bool playing;
    public bool IsPlaying=>playing;
    public string Status{get;private set;}="Sound preview stopped.";

    public void Start(IReadOnlyList<IntegratedDevToolsState.SoundInstance> sounds,Func<string,string> resolve,Vector2 listener,float underWater)
    {
        Stop();
        playing=true;
        Sync(sounds,resolve,listener,0f,underWater);
        if(voices.Count==0)
        {
            playing=false;
            if(string.IsNullOrWhiteSpace(Status)||Status=="Sound preview stopped.")Status="No authored ambient sounds with playable WAV/OGG assets.";
        }
        else Status=$"Playing {voices.Count} ambient sound{(voices.Count==1?"":"s")} - blue point is the simulated listener.";
    }

    public void Sync(IReadOnlyList<IntegratedDevToolsState.SoundInstance> sounds,Func<string,string> resolve,Vector2 listener,float dt,float underWater)
    {
        if(!playing)return;
        sounds??=Array.Empty<IntegratedDevToolsState.SoundInstance>();

        // Ctrl+Z/Ctrl+R restores cloned SoundInstance objects. Key preview voices by an editor-only
        // stable id instead of object reference so unchanged sounds keep their decoder/output alive.
        // This makes undo cost scale with the sounds that actually appear/disappear, not the whole room.
        var liveIds=new HashSet<long>();
        foreach(var sound in sounds)
        {
            if(sound==null)continue;
            long id=IntegratedDevToolsState.EnsureSoundHistoryId(sound);
            if(id>0)liveIds.Add(id);
        }
        foreach(var stale in voices.Keys.Where(k=>!liveIds.Contains(k)).ToArray())
        {
            voices[stale].Dispose();voices.Remove(stale);
        }

        int missing=0,failed=0;string firstFailure=string.Empty;
        foreach(var sound in sounds)
        {
            if(sound==null||string.IsNullOrWhiteSpace(sound.Sample))continue;
            long id=IntegratedDevToolsState.EnsureSoundHistoryId(sound);
            string path=string.Empty;
            try{path=resolve?.Invoke(sound.Sample)??string.Empty;}catch{}
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))
            {
                missing++;
                if(id>0&&voices.Remove(id,out var old))old.Dispose();
                continue;
            }
            if(id>0&&voices.TryGetValue(id,out var existing)&&!string.Equals(existing.FilePath,path,StringComparison.OrdinalIgnoreCase))
            {
                existing.Dispose();voices.Remove(id);
            }
            if(id<=0||!voices.TryGetValue(id,out var voice))
            {
                try{voice=new Voice(sound,path);if(id>0)voices[id]=voice;}
                catch(Exception ex){failed++;if(string.IsNullOrEmpty(firstFailure))firstFailure=ShortFailure(ex);continue;}
            }
            else voice.Rebind(sound);
            try{voice.Update(listener,dt,underWater);}catch(Exception ex){failed++;if(string.IsNullOrEmpty(firstFailure))firstFailure=ShortFailure(ex);}
        }
        if(voices.Count>0)
        {
            Status=$"Playing {voices.Count} ambient sound{(voices.Count==1?"":"s")}";
            if(missing>0||failed>0)Status+=$" | skipped {missing+failed}";
        }
        else if(missing>0)Status="No matching ambient audio file found for the authored sound names.";
        else if(failed>0)Status="Ambient files were found, but audio preview failed"+(string.IsNullOrEmpty(firstFailure)?".":": "+firstFailure);
    }

    public void Stop()
    {
        foreach(var v in voices.Values)try{v.Dispose();}catch{}
        voices.Clear();playing=false;Status="Sound preview stopped.";
    }

    public void Dispose()=>Stop();
}
