using System;
using System.Numerics;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// Shared spatial-bound contract for standalone runtime ports of PlacedObjects.
// Data/Representation decides the editing geometry; runtime renderers must not invent a larger
// influence area than the DevTools gizmo. Falloff/noise remains renderer-specific INSIDE the mask.
internal static class VanillaSpatialGizmoMask
{
    internal enum Kind { None, Radius, GridRect, Quad }

    public static Kind For(IntegratedDevToolsState.ObjectInstance o)
    {
        if (o == null) return Kind.None;
        string rep = o.Representation ?? "";
        if (rep.IndexOf("GridRect", StringComparison.OrdinalIgnoreCase) >= 0) return Kind.GridRect;
        if (rep.IndexOf("Quad", StringComparison.OrdinalIgnoreCase) >= 0) return Kind.Quad;
        if (rep.IndexOf("Resize", StringComparison.OrdinalIgnoreCase) >= 0 ||
            rep.IndexOf("SnowSource", StringComparison.OrdinalIgnoreCase) >= 0) return Kind.Radius;
        return Kind.None;
    }

    public static bool ContainsRadius(Vector2 local, float radius)
        => radius > 0f && local.LengthSquared() <= radius * radius;

    // Normalized spatial influence helper for runtime ports whose VANILLA behaviour uses the
    // expandable gizmo as an influence domain.  Important: this value is meant to drive the
    // object's density/height/strength BEFORE rendering; it must not be used as alpha on an
    // already-rendered fullscreen effect.  1 = fully inside/core, 0 = on/outside the boundary.
    // Individual object renderers remain responsible for their exact vanilla curve/parameters.
    public static float RadiusDistance01(IntegratedDevToolsState.ObjectInstance o, Vector2 worldPoint)
    {
        if(o==null||o.Radius<=0f)return 1f;
        return Math.Clamp((worldPoint-o.Pos).Length()/o.Radius,0f,1f);
    }

    public static float RadiusCubicInfluence01(IntegratedDevToolsState.ObjectInstance o, Vector2 worldPoint)
    {
        float t=RadiusDistance01(o,worldPoint);
        // 1 - easeOutCubic(t) == (1-t)^3. Matches the curve family used by LevelSnowShader,
        // expressed as source influence rather than its inverted `circle` value.
        float k=1f-t;
        return k*k*k;
    }

    // Exact world-space test used by runtime ports. Keeping the test here makes gizmo geometry
    // the authority rather than letting individual shaders invent larger fullscreen influence.
    public static bool ContainsWorldPoint(IntegratedDevToolsState.ObjectInstance o, Vector2 worldPoint)
    {
        if(o==null)return false;
        switch(For(o))
        {
            case Kind.Radius:
                return ContainsRadius(worldPoint-o.Pos,o.Radius);
            case Kind.GridRect:
                if(o.Handles==null||o.Handles.Length<1)return false;
                Vector2 a=o.Pos,b=o.Pos+o.Handles[0];
                float minX=Math.Min(a.X,b.X),maxX=Math.Max(a.X,b.X);
                float minY=Math.Min(a.Y,b.Y),maxY=Math.Max(a.Y,b.Y);
                return worldPoint.X>=minX&&worldPoint.X<=maxX&&worldPoint.Y>=minY&&worldPoint.Y<=maxY;
            case Kind.Quad:
                if(o.Handles==null||o.Handles.Length<3)return false;
                Vector2 p0=o.Pos,p1=o.Pos+o.Handles[0],p2=o.Pos+o.Handles[1],p3=o.Pos+o.Handles[2];
                return InTri(worldPoint,p0,p1,p2)||InTri(worldPoint,p0,p2,p3);
            default:return true;
        }
    }

    private static bool InTri(Vector2 p,Vector2 a,Vector2 b,Vector2 c)
    {
        float s1=Cross(b-a,p-a),s2=Cross(c-b,p-b),s3=Cross(a-c,p-c);
        bool neg=s1<0||s2<0||s3<0, pos=s1>0||s2>0||s3>0;
        return !(neg&&pos);
    }
    private static float Cross(Vector2 a,Vector2 b)=>a.X*b.Y-a.Y*b.X;
}
