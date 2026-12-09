using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

internal static partial class Program
{
    // 0.3.363 - RVE-only Layout organization layers, modeled after the DevTools Objects layer UI.
    // These values never enter Rain World's world/map serialization.
    private const float WorldLayoutLayerDimOpacity=.30f;
    private const float WorldLayoutLayerOverlayW=218f;
    private const float WorldLayoutLayerOverlayH=70f;

    private static string WorldLayoutLayerName(int layer)
        => worldLayoutLayerNames.TryGetValue(layer,out var n)&&!string.IsNullOrWhiteSpace(n)?n:$"Layer {layer}";

    private static bool WorldLayoutRoomInteractive(WorldRoom room)
        => room!=null&&(worldLayoutLayer==0||Math.Clamp(room.LayoutLayer,1,worldLayoutLayerCount)==worldLayoutLayer);

    private static float WorldLayoutRoomOpacity(WorldRoom room)
        => WorldLayoutRoomInteractive(room)?1f:WorldLayoutLayerDimOpacity;

    private static uint WorldLayoutColorAlpha(uint color,float mul)
    {
        uint a=(color>>24)&255u;
        a=(uint)Math.Clamp((int)MathF.Round(a*Math.Clamp(mul,0f,1f)),0,255);
        return (color&0x00FFFFFFu)|(a<<24);
    }

    private static void WorldSetActiveLayoutLayer(int layer)
    {
        worldLayoutLayer=Math.Clamp(layer,0,worldLayoutLayerCount);
        if(worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count&&!WorldLayoutRoomInteractive(worldRooms[worldSelectedRoom]))
        {worldSelectedRoom=-1;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;}
    }

    private static void WorldAssignRoomLayoutLayer(WorldRoom room,int layer)
    {
        if(room==null)return;
        layer=Math.Clamp(layer,1,worldLayoutLayerCount);
        if(room.LayoutLayer==layer)return;
        WorldPushUndo($"Layer {room.Name} -> {layer}");
        room.LayoutLayer=layer;
        WorldMarkLayoutDirty();
        worldStatus=$"{room.Name}: organization layer {layer} ({WorldLayoutLayerName(layer)}).";
        if(worldLayoutLayer>0&&worldLayoutLayer!=layer&&worldSelectedRoom>=0&&worldSelectedRoom<worldRooms.Count&&ReferenceEquals(worldRooms[worldSelectedRoom],room))
        { worldSelectedRoom=-1;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false; }
    }

    private static void WorldAddLayoutLayer()
    {
        if(worldLayoutLayerCount>=99){worldStatus="Layout layers are limited to 99.";return;}
        WorldPushUndo("Add Layout layer");
        worldLayoutLayerCount++;
        worldLayoutLayer=worldLayoutLayerCount;
        if(!worldLayoutLayerNames.ContainsKey(worldLayoutLayer))worldLayoutLayerNames[worldLayoutLayer]=$"Layer {worldLayoutLayer}";
        WorldMarkLayoutDirty();
        worldStatus=$"Added organization layer {worldLayoutLayer}.";
    }

    private static void WorldRemoveLayoutLayer()
    {
        if(worldLayoutLayerCount<=1){worldStatus="Layout must keep at least one organization layer.";return;}
        int removed=worldLayoutLayerCount;
        WorldPushUndo($"Remove Layout layer {removed}");
        int fallback=Math.Max(1,removed-1);
        foreach(var room in worldRooms)if(room.LayoutLayer>=removed)room.LayoutLayer=fallback;
        worldLayoutLayerNames.Remove(removed);
        worldLayoutLayerCount--;
        if(worldLayoutLayer>worldLayoutLayerCount)worldLayoutLayer=worldLayoutLayerCount;
        WorldMarkLayoutDirty();
        worldSelectedRoom=-1;worldDraggingRoom=false;worldDraggingRoomIndex=-1;worldDragUndoCaptured=false;
        worldStatus=$"Removed organization layer {removed}; its rooms moved to layer {fallback}.";
    }

    private static Vector2 WorldLayoutLayerOverlayPos(Vector2 canvasMin,Vector2 canvasMax)
    {
        float x=canvasMax.X-WorldLayoutLayerOverlayW-10f;
        float y=canvasMin.Y+Math.Max(8f,(canvasMax.Y-canvasMin.Y)*.5f-WorldLayoutLayerOverlayH*.5f);
        return new Vector2(x,y);
    }

    private static void WorldUpdateLayoutLayerOverlayHover(Vector2 canvasMin,Vector2 canvasMax)
    {
        if(worldEditMode!=WorldEditMode.Layout){worldLayoutLayerOverlayHovered=false;return;}
        Vector2 p=WorldLayoutLayerOverlayPos(canvasMin,canvasMax),m=ImGui.GetIO().MousePos;
        worldLayoutLayerOverlayHovered=m.X>=p.X&&m.X<=p.X+WorldLayoutLayerOverlayW&&m.Y>=p.Y&&m.Y<=p.Y+WorldLayoutLayerOverlayH;
    }

    private static void WorldStepLayoutLayer(int direction)
    {
        if(direction>0)
        {
            if(worldLayoutLayer==0)WorldSetActiveLayoutLayer(1);
            else WorldSetActiveLayoutLayer(Math.Min(worldLayoutLayerCount,worldLayoutLayer+1));
        }
        else
        {
            if(worldLayoutLayer<=1)WorldSetActiveLayoutLayer(0);
            else WorldSetActiveLayoutLayer(worldLayoutLayer-1);
        }
    }

    private static void WorldDrawLayoutLayerOverlay(Vector2 canvasMin,Vector2 canvasMax)
    {
        if(worldEditMode!=WorldEditMode.Layout)return;
        Vector2 p=WorldLayoutLayerOverlayPos(canvasMin,canvasMax);
        ImGui.SetCursorScreenPos(p);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding,4f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(5,6));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(4,4));
        ImGui.PushStyleColor(ImGuiCol.ChildBg,new Vector4(.075f,.085f,.105f,.96f));
        RexImGui.BeginChild("##world_layout_layers",new Vector2(WorldLayoutLayerOverlayW,WorldLayoutLayerOverlayH),true,ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);

        // Deliberately mirrors the DevTools Objects strip: name | up | current | down | count.
        // The only extra concept is that Layout layers are finite/created, so +/- below changes
        // the number of available organizational layers instead of exposing all 1..99 forever.
        if(worldLayoutLayer>0)
        {
            string name=worldLayoutLayerNames.TryGetValue(worldLayoutLayer,out var n)?n:string.Empty;
            ImGui.SetNextItemWidth(78f);
            bool layerNameChanged=RexImGui.InputTextWithHint("##world_layout_layer_name","name",ref name,32);
            if(ImGui.IsItemActivated())WorldPushUndo($"Rename Layout layer {worldLayoutLayer}");
            if(layerNameChanged)
            {
                string old=worldLayoutLayerNames.TryGetValue(worldLayoutLayer,out var ov)?ov:string.Empty;
                if(!string.Equals(old,name,StringComparison.Ordinal))
                {
                    if(string.IsNullOrWhiteSpace(name))worldLayoutLayerNames.Remove(worldLayoutLayer);else worldLayoutLayerNames[worldLayoutLayer]=name.Trim();
                    WorldMarkLayoutDirty();
                }
            }
        }
        else
        {
            ImGui.BeginDisabled();ImGui.SetNextItemWidth(78f);string allName=string.Empty;RexImGui.InputTextWithHint("##world_layout_layer_all_name","no name",ref allName,8);ImGui.EndDisabled();
        }
        ImGui.SameLine();
        DrawLayerArrowButton("##world_layout_layer_up",true,()=>WorldStepLayoutLayer(+1));
        ImGui.SameLine();
        string layerText=worldLayoutLayer==0?"ALL":worldLayoutLayer.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Vector2 textSz=ImGui.CalcTextSize(layerText);ImGui.Dummy(new Vector2(34f,23f));Vector2 r0=ImGui.GetItemRectMin(),r1=ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddText((r0+r1-textSz)*.5f,ImGui.GetColorU32(ImGuiCol.Text),layerText);
        if(worldLayoutLayer>0&&ImGui.IsItemHovered()){RexImGui.BeginTooltip();ImGui.TextUnformatted(WorldLayoutLayerName(worldLayoutLayer));ImGui.EndTooltip();}
        ImGui.SameLine();
        DrawLayerArrowButton("##world_layout_layer_down",false,()=>WorldStepLayoutLayer(-1));
        ImGui.SameLine();
        int count=worldLayoutLayer==0
            ? worldRooms.Count(WorldRoomVisibleForVisualTimeline)
            : worldRooms.Count(r=>WorldRoomVisibleForVisualTimeline(r)&&Math.Clamp(r.LayoutLayer,1,worldLayoutLayerCount)==worldLayoutLayer);
        ImGui.TextDisabled(count.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if(RexImGui.SmallButton("+ Add layer"))WorldAddLayoutLayer();
        ImGui.SameLine();
        ImGui.BeginDisabled(worldLayoutLayerCount<=1);
        if(RexImGui.SmallButton("- Remove layer"))WorldRemoveLayoutLayer();
        ImGui.EndDisabled();
        ImGui.SameLine();ImGui.TextDisabled($"{worldLayoutLayerCount} total");

        ImGui.EndChild();
        ImGui.PopStyleColor();ImGui.PopStyleVar(3);
    }

}
