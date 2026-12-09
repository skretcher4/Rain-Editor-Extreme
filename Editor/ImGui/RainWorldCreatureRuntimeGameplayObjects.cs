using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Rain_Editor_Xtreme;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal sealed partial class RainWorldCreatureRuntime
{
    // Called immediately before BodyChunk.Update, matching the placement of PlayerPushback.Update
    // and the anti-stranding velocity writes in the source creature Update methods.
    private void ApplyGameplayPlacedObjectsPrePhysics(RainWorldCreatureInstance c,LevelDocument doc)
    {
        var state=IntegratedDevToolsRuntime.State;
        if(state?.Objects==null||c?.MainChunk==null)return;

        // Source additionally requires Player.Consious and grabbedBy.Count == 0. Those two
        // player-specific states are not represented by RainWorldCreatureInstance; Dead is the
        // closest available runtime guard, while the force/room clamp below is source-exact.
        if(!c.Dead && c.Template?.Type=="Slugcat")
        {
            foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"PlayerPushback"))
            {
                float rad=RainWorldGameplayPlacedObjects.Radius(o);Vector2 dir=RainWorldGameplayPlacedObjects.Direction(o);
                if(rad<=0f||dir.LengthSquared()<.000001f)continue;
                foreach(var ch in c.Chunks)
                {
                    Vector2 p=RainWorldGameplayPlacedObjects.ClampToRoom(ch.Pos,doc);
                    float dist=Vector2.Distance(p,o.Pos);
                    if(dist<rad)ch.Vel+=dir*(5f*InverseLerpGameplay(rad,rad-60f,dist));
                }
            }
        }

        // BigEel.NewRoom and MSC Inspector.NewRoom collect NoLeviathanStrandingZone directly
        // from roomSettings.placedObjects without testing PlacedObject.active. Preserve that subtle
        // source behavior by requesting inactive markers too; filters do not erase them from the list.
        if(c.Template?.Type=="BigEel")
        {
            foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"NoLeviathanStrandingZone",activeOnly:false))
            {
                if(Vector2.Distance(c.MainChunk.Pos,o.Pos)>=1000f)continue;
                float rad=RainWorldGameplayPlacedObjects.Radius(o);Vector2 dir=RainWorldGameplayPlacedObjects.Direction(o);
                if(rad<=0f||dir.LengthSquared()<.000001f)continue;
                for(int i=0;i<Math.Max(0,c.Chunks.Count-2);i++)
                {
                    float dist=Vector2.Distance(c.Chunks[i].Pos,o.Pos);
                    if(dist<rad)c.Chunks[i].Vel+=dir*(1.4f*InverseLerpGameplay(rad,rad/5f,dist));
                }
            }
        }

        // MoreSlugcats.Inspector uses the same marker but a different force: it checks
        // mainBodyChunk within 1000, firstChunk within Rad, then writes only bodyChunks[0]
        // with 2.4 * InverseLerp(Rad, Rad/5, distance). In this runtime MainChunk/chunk 0
        // represent those source chunks.
        if(c.Template?.Type=="Inspector"&&c.Chunks.Count>0)
        {
            foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"NoLeviathanStrandingZone",activeOnly:false))
            {
                if(Vector2.Distance(c.MainChunk.Pos,o.Pos)>=1000f)continue;
                float rad=RainWorldGameplayPlacedObjects.Radius(o);Vector2 dir=RainWorldGameplayPlacedObjects.Direction(o);
                if(rad<=0f||dir.LengthSquared()<.000001f)continue;
                float dist=Vector2.Distance(c.Chunks[0].Pos,o.Pos);
                if(dist<rad)c.Chunks[0].Vel+=dir*(2.4f*InverseLerpGameplay(rad,rad/5f,dist));
            }
        }

        // HarmfulSteam.Update: only SteamSmoke particles with life > .9 are dangerous; the source
        // tests the BodyChunk contact-projected point and applies stun=100 on first hit.
        if(c.StunTicks==0)
        {
            foreach(var ch in c.Chunks)
            {
                Vector2 cp=ch.Pos+ch.ContactPoint*(ch.Rad+30f);
                if(RainWorldPlacedObjectRuntimeRenderer.GameplayHarmfulSteamHits(cp)){c.StunTicks=100;c.Behavior="Stunned / HarmfulSteam";break;}
            }
        }

        // WindRect.Update: only AffectGroup.Creatures acts on Creature PhysicalObjects.
        // Target velocity oscillates at game.clock/40*2 and each BodyChunk samples overlap using
        // the same eight cardinal/diagonal test points. Ground/contact attenuation mirrors source.
        foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"WindRect"))
        {
            var tk=(o.RawData??"").Split('~');
            float F(int i,float d=0f)=>i>=0&&i<tk.Length&&float.TryParse(tk[i],System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out var v)?v:d;
            string group=tk.Length>7?tk[7]:"Visuals";if(!group.Equals("Creatures",StringComparison.OrdinalIgnoreCase))continue;
            Vector2 h0=new(F(0,0),F(1,40)),h1=new(F(2,40),F(3,40)),h2=new(F(4,40),F(5,0));float velTarget=F(6,0)*(80f+10f*MathF.Sin(c.AgeTicks/40f*2f));
            bool InQuad(Vector2 q){q-=o.Pos;static float Cross(Vector2 a,Vector2 b,Vector2 p)=>(b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);Vector2 a=Vector2.Zero,b=h0,d=h2,e=h1;float c1=Cross(a,b,q),c2=Cross(b,e,q),c3=Cross(e,d,q),c4=Cross(d,a,q);return (c1>=0&&c2>=0&&c3>=0&&c4>=0)||(c1<=0&&c2<=0&&c3<=0&&c4<=0);}
            Vector2[] tests={new(0,1),new(1,0),new(0,-1),new(-1,0),new(.70710677f,.70710677f),new(.70710677f,-.70710677f),new(-.70710677f,-.70710677f),new(-.70710677f,.70710677f)};
            foreach(var ch in c.Chunks)
            {
                int hit=0;foreach(var q in tests)if(InQuad(ch.Pos+q*ch.Rad))hit++;if(hit==0)continue;
                float overlap=hit/8f,num=1f;
                // WindRect source: grounded Creature chunks get half force; a wall on the windward
                // side reduces it to 10%. ContactPoint comes from BodyChunk terrain collision.
                if(ch.ContactPoint.Y==-1)num=.5f;
                if(ch.ContactPoint.X==-MathF.Sign(velTarget))num*=.1f;
                float force=num*.02f*overlap/(ch.Mass+.5f);
                if(MathF.Sign(ch.Vel.X)!=MathF.Sign(velTarget)||MathF.Abs(ch.Vel.X)<=MathF.Abs(velTarget))ch.Vel.X=ch.Vel.X+(velTarget-ch.Vel.X)*force;
            }
        }

        // ARKillRect.Update: contact-projected BodyChunk tile inside GridRect => Creature.Die().
        foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"ARKillRect"))
        {
            float ax=MathF.Floor(MathF.Min(o.Pos.X,o.Pos.X+o.Handle.X)/20f),ay=MathF.Floor(MathF.Min(o.Pos.Y,o.Pos.Y+o.Handle.Y)/20f),bx=MathF.Floor(MathF.Max(o.Pos.X,o.Pos.X+o.Handle.X)/20f),by=MathF.Floor(MathF.Max(o.Pos.Y,o.Pos.Y+o.Handle.Y)/20f);
            foreach(var ch in c.Chunks)
            {
                Vector2 cp=ch.Pos+ch.ContactPoint*(ch.Rad+30f);
                int tx=(int)MathF.Floor(cp.X/20f),ty=(int)MathF.Floor(cp.Y/20f);
                if(tx>=ax&&tx<=bx&&ty>=ay&&ty<=by){c.Dead=true;c.Behavior="Dead / ARKillRect";break;}
            }
        }

        // MudPit.Update: rectangular surface slows horizontal BodyChunk speed while immersed.
        foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"MudPit"))
        {
            float x0=MathF.Min(o.Pos.X,o.Pos.X+o.Handle.X),x1=MathF.Max(o.Pos.X,o.Pos.X+o.Handle.X),yTop=MathF.Max(o.Pos.Y,o.Pos.Y+o.Handle.Y);
            bool touched=false;
            foreach(var ch in c.Chunks)
            {
                if(ch.Pos.X+ch.Rad<x0||ch.Pos.X-ch.Rad>x1)continue;float dy=ch.Pos.Y-yTop;if(dy>ch.Rad)continue;
                float chord=dy<0?ch.Rad:MathF.Sqrt(MathF.Max(0,ch.Rad*ch.Rad-dy*dy));
                if(ch.Pos.X+chord<x0||ch.Pos.X-chord>x1)continue;
                RainWorldPlacedObjectRuntimeRenderer.GameplayMudContact(o,ch);
                if(ch.Vel.Length()>1f)
                {
                    touched=true;float factor=InverseLerpGameplay(0,5,ch.Rad-dy),speed=MathF.Abs(ch.Vel.X);
                    const float minSpeed=2f,mult=.75f,linear=1.3f;
                    if(speed>minSpeed)speed=MathF.Max(MathF.Max(speed*(1-factor*mult),speed-linear*factor),minSpeed);
                    ch.Vel.X=MathF.Sign(ch.Vel.X)*speed;
                }
            }
            if(touched)c.Behavior=c.Behavior.Contains("Mud",StringComparison.Ordinal)?c.Behavior:c.Behavior+" / MudPit";
        }

        // MoreSlugcats.MSArteryWaterFlow: radial firstChunk push. The source ramps PushIntensity
        // from inverse gravity; runtime room gravity is resolved by the same Room Settings/effect layer.
        foreach(var o in RainWorldGameplayPlacedObjects.OfType(state,"MSArteryPush"))
        {
            float rad=o.Handle.Length();if(rad<=.001f||c.MainChunk==null)continue;float dist=Vector2.Distance(c.MainChunk.Pos,o.Pos);if(dist>=rad)continue;Vector2 dir=Vector2.Normalize(o.Handle);float zeroG;if(ReferenceEquals(state,IntegratedDevToolsRuntime.State))zeroG=Math.Max(IntegratedDevToolsRuntime.Amount("ZeroG"),IntegratedDevToolsRuntime.Amount("BrokenZeroG"));else{zeroG=0f;foreach(var ef in state.Effects)if(ef!=null&&(ef.Type.Equals("ZeroG",StringComparison.OrdinalIgnoreCase)||ef.Type.Equals("BrokenZeroG",StringComparison.OrdinalIgnoreCase)))zeroG=Math.Max(zeroG,ef.Amount);}float grav=Math.Clamp(1f-zeroG,0f,1f);float push=InverseLerpGameplay(1,0,grav);if(push<=.2f)continue;float waterFriction=Math.Clamp(c.WaterFriction,0f,1f),retard=0f;float wt=InverseLerpGameplay(.94f,.96f,waterFriction*(1-retard));float strength=(40f+(2000f-40f)*wt)*push;if(c.MainChunk.Submersion<.5f)strength=25f*push;float mass=0f;foreach(var ch in c.Chunks)mass+=ch.Mass;c.MainChunk.Vel+=dir*(strength*(dist/rad)*InverseLerpGameplay(-1,5,mass));
        }

        // SkyWhaleAI FollowPath / SkyWhaleNodePath: pathfinding nodes are line segments. The vanilla
        // path is greedily ordered by distance to node.owner.pos, targets ClosestPoint on the current
        // segment, may jump to a later segment if its closest point is nearer, and advances under 100px.
        if(c.Template?.Family=="SkyWhale"&&c.MainChunk!=null&&!c.ManualDestination)
            ApplySkyWhalePlacedPath(c,state);
    }

    private sealed class RexSkyWhalePathState
    {
        public readonly List<IntegratedDevToolsState.ObjectInstance> Nodes=new();
        public int Current; public Vector2 Previous;
        public int Revision=-1;
    }
    private readonly Dictionary<int,RexSkyWhalePathState> rveSkyWhalePaths=new();

    private static Vector2 ClosestOnSegmentGameplay(Vector2 a,Vector2 b,Vector2 p)
    {
        Vector2 ab=b-a;float d=ab.LengthSquared();if(d<.000001f)return a;float t=Math.Clamp(Vector2.Dot(p-a,ab)/d,0f,1f);return a+ab*t;
    }
    private void ApplySkyWhalePlacedPath(RainWorldCreatureInstance c,IntegratedDevToolsState state)
    {
        var all=RainWorldGameplayPlacedObjects.OfType(state,"SkyWhalePathfinding").ToList();if(all.Count==0){rveSkyWhalePaths.Remove(c.Id);return;}
        if(!rveSkyWhalePaths.TryGetValue(c.Id,out var ps)){ps=new RexSkyWhalePathState();rveSkyWhalePaths[c.Id]=ps;}
        if(ps.Revision!=state.Revision||ps.Nodes.Count==0)
        {
            ps.Nodes.Clear();var pool=new List<IntegratedDevToolsState.ObjectInstance>(all);Vector2 at=c.MainChunk.Pos;
            while(pool.Count>0){int bi=0;float bd=Vector2.Distance(at,pool[0].Pos);for(int i=1;i<pool.Count;i++){float d=Vector2.Distance(at,pool[i].Pos);if(d<bd){bd=d;bi=i;}}var n=pool[bi];pool.RemoveAt(bi);ps.Nodes.Add(n);at=ClosestOnSegmentGameplay(n.Pos,n.Pos+n.Handle,at);}
            ps.Current=0;ps.Previous=c.MainChunk.Pos;ps.Revision=state.Revision;
        }
        if(ps.Current>=ps.Nodes.Count){ps.Current=0;ps.Previous=c.MainChunk.Pos;}
        var cur=ps.Nodes[ps.Current];Vector2 target=ClosestOnSegmentGameplay(cur.Pos,cur.Pos+cur.Handle,c.MainChunk.Pos);float curD=Vector2.Distance(c.MainChunk.Pos,target);
        // SkyWhaleAI tests other path nodes and moves forward if a later node is already closer.
        for(int i=ps.Current+1;i<ps.Nodes.Count;i++){Vector2 q=ClosestOnSegmentGameplay(ps.Nodes[i].Pos,ps.Nodes[i].Pos+ps.Nodes[i].Handle,c.MainChunk.Pos);float d=Vector2.Distance(c.MainChunk.Pos,q);if(d<curD){ps.Current=i;cur=ps.Nodes[i];target=q;curD=d;break;}}
        c.Destination=target;c.HasDestination=true;c.Behavior="FollowPath / SkyWhalePathfinding";
        Vector2 line=target-ps.Previous;float ll=line.Length();if(ll>.0001f)line/=ll;
        if(curD<100f||Vector2.Dot(line,c.MainChunk.Pos-target)>-50f){ps.Previous=target;ps.Current++;if(ps.Current>=ps.Nodes.Count)ps.Current=0;}
    }

    // CentipedeAI.Update() source branch. Before the attractor roll Rain World first rolls the
    // random-room candidate (1/3 for Centiwing, 1/100 otherwise); only if that branch misses does
    // it roll 2.5% for a random CentipedeAttractor and Custom.RNV() * (Rad * Random.value).
    // The full IdleScore also contains AImap/tracker terms unavailable in this lightweight runtime;
    // its placed-object +1000 term is represented by preferring the selected attractor candidate.
    private bool TryCentipedeAttractorIdle(RainWorldCreatureInstance c,LevelDocument doc)
    {
        if(c?.Template?.Family!="Centipede"||c.ManualDestination)return false;
        var state=IntegratedDevToolsRuntime.State;if(state?.Objects==null)return false;
        // CentipedeAI.NewRoom also scans roomSettings.placedObjects by type only, without active.
        var attractors=RainWorldGameplayPlacedObjects.OfType(state,"CentipedeAttractor",activeOnly:false).ToArray();
        if(attractors.Length==0)return false;
        bool centiwing=c.Template?.Type?.Equals("Centiwing",StringComparison.OrdinalIgnoreCase)==true;
        if(rng.NextDouble()<1.0/(centiwing?3.0:100.0))return false;
        if(rng.NextDouble()>=.02500000037252903)return false;
        var o=attractors[rng.Next(attractors.Length)];float rad=RainWorldGameplayPlacedObjects.Radius(o);
        double a=rng.NextDouble()*Math.PI*2.0;Vector2 rnv=new((float)Math.Cos(a),(float)Math.Sin(a));
        Vector2 p=o.Pos+rnv*(rad*(float)rng.NextDouble());
        c.Destination=ClampWorld(p,doc);c.HasDestination=true;c.Behavior="Idle / CentipedeAttractor";
        return true;
    }

    // ScavengerTradeSpot.Update does NOT make arbitrary scavengers walk to the marker.
    // It only assigns AI.tradeSpot on the leader of the ScavengersWorldAI.Trader squad for this room.
    // The standalone creature runtime has no ScavengersWorldAI/Trader/Squad graph, so doing anything
    // here would invent behavior that does not exist in Rain World. Keep the hook explicit and inert.
    private bool TryScavengerGameplayIdle(RainWorldCreatureInstance c,LevelDocument doc)
    {
        return false;
    }

    private void ApplyNoSpearStickZoneToSupportedTongues(RainWorldCreatureInstance c)
    {
        // The selected object affects Spear, Player.Tongue and TubeWorm in the game. All three
        // source paths scan roomSettings.placedObjects directly by type and do not test active.
        // The standalone editor currently has no Player/TubeWorm tongue or weapon runtime.
        // LizardTongue is a different class and is deliberately NOT affected. Keeping this method
        // explicit prevents the common but incorrect behavior of applying the zone to every tongue.
    }

    private static float InverseLerpGameplay(float a,float b,float v)=>a==b?0f:Math.Clamp((v-a)/(b-a),0f,1f);
}
