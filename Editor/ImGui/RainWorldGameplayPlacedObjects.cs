using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Rain World 1.11.8 Gameplay placed-object glue shared by the standalone object and creature runtimes.
// This class intentionally contains only the 16 Gameplay entries selected for the 0.3.205 pass.
internal static class RainWorldGameplayPlacedObjects
{
    internal static readonly HashSet<string> Scope=new(StringComparer.OrdinalIgnoreCase)
    {
        "Filter","CompetitiveFilter","PrinceFilter","NoSpearStickZone","PlayerPushback","CentipedeAttractor",
        "VoidSpawnEgg","ScavengerOutpost","TradeOutpost","ScavengerTreasury","ExitSymbolShelter",
        "ExitSymbolAncientShelter","ExitSymbolHidden","NoLeviathanStrandingZone","NeuronSpawner","DeathFallFocus"
    };

    // PlacedObject.deactivattable exceptions from Assembly-CSharp 1.11.8. Of the selected 16,
    // only the three filter objects themselves are excluded; the generic set is retained here so
    // a selected filter can faithfully gate any other runtime object in its radius.
    private static readonly HashSet<string> NonDeactivatable=new(StringComparer.OrdinalIgnoreCase)
    {
        "CustomDecal","Filter","RippleLevelFilter","PrinceFilter","RippleEggFilter","RippleEggDestination",
        "WarpFilter","SuperSlope","CurvedSlope","LocalTerrain","CompetitiveFilter","TerrainHandle"
    };

    internal static float Radius(IntegratedDevToolsState.ObjectInstance o)
    {
        if(o==null)return 0f;
        Vector2 h=o.Handle;
        if(h.LengthSquared()<.000001f && o.HasPrimaryHandle)h=new Vector2(o.Radius,0f);
        float r=h.Length();
        return r>.0001f?r:Math.Max(0f,o.Radius);
    }

    internal static Vector2 Direction(IntegratedDevToolsState.ObjectInstance o)
    {
        if(o==null)return Vector2.Zero;
        Vector2 h=o.Handle;
        return h.LengthSquared()>.000001f?Vector2.Normalize(h):Vector2.Zero;
    }

    internal static bool Inside(IntegratedDevToolsState.ObjectInstance o,Vector2 p)
    {
        float r=Radius(o);return r>0f&&Vector2.DistanceSquared(o.Pos,p)<r*r;
    }

    internal static IEnumerable<IntegratedDevToolsState.ObjectInstance> OfType(IntegratedDevToolsState state,string type,bool activeOnly=true)
    {
        if(state?.Objects==null)yield break;
        if(ReferenceEquals(state,IntegratedDevToolsRuntime.State))
        {
            var indexed=IntegratedDevToolsRuntime.GetObjects(type);
            for(int i=0;i<indexed.Count;i++)
            {
                var o=indexed[i];
                if(o==null)continue;
                if(activeOnly&&!ObjectActiveStandalone(state,o))continue;
                yield return o;
            }
            yield break;
        }
        foreach(var o in state.Objects)
        {
            if(o==null||!o.Type.Equals(type,StringComparison.OrdinalIgnoreCase))continue;
            if(activeOnly&&!ObjectActiveStandalone(state,o))continue;
            yield return o;
        }
    }

    // RoomSettings.GetDeactivatablePlacedObjects() + DeactivatePlacedObject() semantics for the
    // session state the standalone editor actually has. FilterData.Active(..., timelinePoint:null)
    // is true. CompetitiveFilterData.Active and PrinceFilterData.Active are false without their
    // respective CompetitiveGameSession / StoryGameSession, so they deactivate deactivatable
    // objects in their radius. We do not invent a fake campaign/session here.
    internal static bool ObjectActiveStandalone(IntegratedDevToolsState state,IntegratedDevToolsState.ObjectInstance o)
    {
        // The editor preview has no real StoryGameSession / CompetitiveGameSession. 0.3.237
        // treated that missing session as a *failed* CompetitiveFilter/PrinceFilter and therefore
        // silently hid every deactivatable object inside their radii. That is correct for neither
        // editing nor Rain World's actual room load (where a concrete session is always supplied).
        // Until the preview has an explicit campaign/session selector, never let a session-owned
        // filter suppress the visual runtime. Export remains vanilla; Rain World evaluates the
        // filters itself with the real session.
        return o!=null;
    }

    internal static Vector2 ClampToRoom(Vector2 p,Rain_Editor_Xtreme.LevelDocument doc)
    {
        float w=Math.Max(0f,RainWorldRoomSpace.RuntimeWidth(doc)*20f);
        float h=Math.Max(0f,RainWorldRoomSpace.RuntimeHeight(doc)*20f);
        return new Vector2(Math.Clamp(p.X,0f,w),Math.Clamp(p.Y,0f,h));
    }

    internal static int TerrainLikeRoomGetTile(Rain_Editor_Xtreme.LevelDocument doc,int tx,int ty)
    {
        // Room.GetTile(x,y) clamps out-of-bounds coordinates to the nearest edge tile when
        // DefaultTile is null. If that clamped edge is a ShortcutEntrance, the returned proxy
        // tile changes only that Terrain to Solid. Reproduce the Terrain portion used by these
        // Gameplay objects; shortcut index itself is not consulted by any selected predicate.
        int w=RainWorldRoomSpace.RuntimeWidth(doc),h=RainWorldRoomSpace.RuntimeHeight(doc);
        if(w<=0||h<=0)return 1;
        if(tx>=0&&ty>=0&&tx<w&&ty<h)return RainWorldRoomSpace.RuntimeTerrainAt(doc,tx,ty);
        int cx=Math.Clamp(tx,0,w-1),cy=Math.Clamp(ty,0,h-1);
        int t=RainWorldRoomSpace.RuntimeTerrainAt(doc,cx,cy);
        return t==7?1:t;
    }

    internal static bool Solid(Rain_Editor_Xtreme.LevelDocument doc,int tx,int ty)
    {
        // Room.Tile.IsSolid() in Rain World 1.11.8 is exactly Terrain == TerrainType.Solid.
        // editor GeoType 1 is the wall/solid terrain. ShortcutEntrance (7), slopes and
        // platforms are non-solid when queried in-bounds.
        return TerrainLikeRoomGetTile(doc,tx,ty)==1;
    }

    internal static Vector2 TileCenter(int tx,int ty)=>new(tx*20f+10f,ty*20f+10f);
}
