using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Rain_Editor_Xtreme.ImGuiFrontend;

// 2026-11-12: RegionKit "Echo Extender" authoring, inline in the EEGhostSpot parameter panel.
// The echo is region-level (one per region); the ghost room is always the room being edited,
// picked up automatically — there is no room picker. Parameters live inside the .RE [Echoes]
// section; ProjectSystem materializes world/<acr>/echoSettings.txt + echoConv.txt (or the
// modify/world/<low>/ overlay for official regions) on every edit, with backups.
internal static partial class Program
{
    private static readonly string[] EchoPredefinedSongs={"NA_32 - Else1","NA_33 - Else2","NA_34 - Else3","NA_35 - Else4","NA_36 - Else5","NA_37 - Else6","NA_38 - Else7","NA_06 - Past Echoes","NA_42 - Else8","RWTW_ST_ELSE_01","RWTW_ST_ELSE_02","RWTW_ST_ELSE_03","RWTW_ST_ELSE_04","RWTW_ST_ELSE_05"};
    private static readonly string[] EchoPrimingOptions={"Auto (default)","Required","Not required","Saint"};

    private static string echoSongInput=string.Empty;

    private static float EchoParamControlWidth()
    {
        float avail=Math.Max(1f,ImGui.GetContentRegionAvail().X);
        return Math.Clamp(avail*.55f,150f,220f);
    }

    // The placed EEGhostSpot lives in the room being edited; the room's region comes from the
    // room name (DT_C29 -> DT; GATE_DM_DT prefers the project's acronym).
    private static string EchoRegionFromRoom(string room)
    {
        var regions=ProjectEchoRegions(currentProject);
        if(!string.IsNullOrWhiteSpace(room))
        {
            room=room.Trim();
            if(room.StartsWith("GATE_",StringComparison.OrdinalIgnoreCase))
            {
                string primary=ProjectNormalizeAcronym(currentProject?.Acronym??string.Empty);
                foreach(string part in room.Split('_'))
                {
                    string p2=ProjectNormalizeAcronym(part);
                    if(p2.Length>0&&regions.Contains(p2,StringComparer.OrdinalIgnoreCase)&&(primary.Length==0||p2.Equals(primary,StringComparison.OrdinalIgnoreCase)))return p2;
                }
                foreach(string part in room.Split('_'))
                {
                    string p2=ProjectNormalizeAcronym(part);
                    if(p2.Length>0&&regions.Contains(p2,StringComparer.OrdinalIgnoreCase))return p2;
                }
            }
            else
            {
                int us=room.IndexOf('_');
                string prefix=us>0?room[..us]:room;
                string acr=ProjectNormalizeAcronym(prefix);
                if(acr.Length>0&&(regions.Count==0||regions.Contains(acr,StringComparer.OrdinalIgnoreCase)))return acr;
            }
        }
        return ProjectNormalizeAcronym(currentProject?.Acronym??string.Empty);
    }

    private static void DevDrawEchoSettings(string currentRoom)
    {
        ProjectEchoFlush(force:false);
        if(currentProject==null||currentProject.Kind!=RexProjectKind.World)
        {
            ImGui.TextDisabled("Open a project first.");
            return;
        }
        string room=string.IsNullOrWhiteSpace(currentRoom)?string.Empty:currentRoom.Trim();
        if(room.Length==0)
        {
            ImGui.TextDisabled("Open a room to configure the echo.");
            return;
        }
        string acr=EchoRegionFromRoom(room);
        var cfg=ProjectEchoConfigFor(currentProject,acr);
        bool changed=false;

        ImGui.TextDisabled(room);
        if(ImGui.Checkbox("Enabled",ref cfg.Enabled))changed=true;

        changed|=DrawEchoSongPicker(cfg);
        ImGui.SetNextItemWidth(EchoParamControlWidth());
        changed|=RexImGui.SliderFloat("Size",ref cfg.Size,0.25f,3f,"%.2f");
        ImGui.SetNextItemWidth(EchoParamControlWidth());
        changed|=RexImGui.SliderFloat("Radius",ref cfg.Radius,0.5f,20f,"%.1f");
        ImGui.SetNextItemWidth(EchoParamControlWidth());
        int karma=cfg.MinKarma;
        if(RexImGui.SliderInt("Min Karma",ref karma,-1,9,karma<0?"dynamic":"%d")){cfg.MinKarma=karma;changed=true;}
        ImGui.SetNextItemWidth(EchoParamControlWidth());
        changed|=RexImGui.SliderInt("Min Karma Cap",ref cfg.MinKarmaCap,0,9,"%d");

        ImGui.SetNextItemWidth(EchoParamControlWidth());
        int priming=Math.Clamp(cfg.Priming,0,EchoPrimingOptions.Length-1);
        if(RexImGui.BeginCombo("Priming",EchoPrimingOptions[priming]))
        {
            for(int i=0;i<EchoPrimingOptions.Length;i++)
            {
                bool sel=i==priming;
                if(RexImGui.Selectable(EchoPrimingOptions[i],sel)){cfg.Priming=i;changed=true;}
                if(sel)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(EchoParamControlWidth());
        changed|=RexImGui.SliderFloat("Default Flip",ref cfg.DefaultFlip,-1f,1f,"%.2f");

        ImGui.TextDisabled("Spawns on");
        bool[] spawn=cfg.TimelineSpawn;
        if(spawn==null||spawn.Length!=ProjectEchoTimelines.Length)spawn=Enumerable.Repeat(true,ProjectEchoTimelines.Length).ToArray();
        for(int row=0;row<2;row++)
        {
            for(int col=0;col<5;col++)
            {
                int i=row*5+col;
                if(col>0)ImGui.SameLine();
                bool checkedNow=spawn[i];
                if(ImGui.Checkbox(RexTimelineCatalog.DisplayName(ProjectEchoTimelines[i])+"##echotimeline"+i,ref checkedNow)){spawn[i]=checkedNow;cfg.TimelineSpawn=spawn;changed=true;}
            }
        }

        // Language — the game reads echoConv_<ACR>.txt from Text_<lang>/; English falls back to world/<acr>/echoConv.txt.
        ImGui.SetNextItemWidth(EchoParamControlWidth());
        if(RexImGui.BeginCombo("Language",EchoLanguageName(devEchoLang)))
        {
            foreach(var lang in ProjectEchoLanguages)
            {
                bool sel=devEchoLang.Equals(lang.Code,StringComparison.OrdinalIgnoreCase);
                if(RexImGui.Selectable(lang.Name,sel))devEchoLang=lang.Code;
                if(sel)ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        ImGui.Spacing();
        ImGui.TextDisabled("Dialogue");
        string langText=EchoLanguageText(cfg,devEchoLang);
        if(RexImGui.InputTextMultiline("##echoconversation"+"_"+devEchoLang,ref langText,4096,new Vector2(-1,150),ImGuiInputTextFlags.AllowTabInput)){EchoSetLanguageText(cfg,devEchoLang,langText);changed=true;}
        string statusLine=EchoLanguageStatus(cfg,devEchoLang);
        if(statusLine.Length>0)ImGui.TextDisabled(statusLine);
        ImGui.PopItemWidth();

        RexImGui.Separator();
        string settingsPath=ProjectEchoSettingsPath(currentProject,acr);
        string convPath=devEchoLang.Equals("eng",StringComparison.OrdinalIgnoreCase)?ProjectEchoConversationPath(currentProject,acr):ProjectEchoLanguageConversationPath(currentProject,acr,devEchoLang);
        string relSettings=ProjectEchoRelPath(currentProject,settingsPath),relConv=ProjectEchoRelPath(currentProject,convPath);
        if(cfg.Enabled)ImGui.TextDisabled(relSettings+"  +  "+relConv);
        else ImGui.TextDisabled("Echo off - the files are removed from the mod folder when you disable it.");

        if(changed){cfg.Room=room;ProjectEchoStateChanged();}
    }

    private static bool DrawEchoSongPicker(ProjectEchoSettings cfg)
    {
        bool changed=false;
        ImGui.SetNextItemWidth(EchoParamControlWidth());
        if(!RexImGui.BeginCombo("Song",cfg.Song))return changed;

        void Group(string label)=>ImGui.TextDisabled(label);
        void Pick(string song)
        {
            if(RexImGui.Selectable(song,song.Equals(cfg.Song,StringComparison.OrdinalIgnoreCase))){cfg.Song=song;changed=true;}
        }

        bool known=false;
        foreach(string s in EchoPredefinedSongs)if(s.Equals(cfg.Song,StringComparison.OrdinalIgnoreCase)){known=true;break;}
        var projectSongs=new List<string>();
        if(currentProject.CustomMusic)projectSongs=ProjectEchoProjectSongs(currentProject);
        foreach(string s in projectSongs)if(s.Equals(cfg.Song,StringComparison.OrdinalIgnoreCase)){known=true;break;}
        if(!known)foreach(string s in currentProject.EchoSongs)if(s.Equals(cfg.Song,StringComparison.OrdinalIgnoreCase)){known=true;break;}

        if(!known&&!string.IsNullOrWhiteSpace(cfg.Song))Pick(cfg.Song);
        Group("Echo songs");
        foreach(string s in EchoPredefinedSongs)Pick(s);
        if(projectSongs.Count>0)
        {
            Group("Project songs");
            foreach(string s in projectSongs)Pick(s);
        }
        if(currentProject.EchoSongs.Count>0)
        {
            Group("Custom");
            for(int i=0;i<currentProject.EchoSongs.Count;i++)
            {
                string s=currentProject.EchoSongs[i];
                if(RexImGui.Selectable(s+"##echosongcustom"+i,s.Equals(cfg.Song,StringComparison.OrdinalIgnoreCase))){cfg.Song=s;changed=true;}
                ImGui.SameLine();
                if(RexImGui.Button("x##echosongcustomx"+i,new Vector2(22,0)))
                {
                    string removed=currentProject.EchoSongs[i];
                    currentProject.EchoSongs.RemoveAt(i);
                    if(cfg.Song.Equals(removed,StringComparison.OrdinalIgnoreCase))cfg.Song=EchoPredefinedSongs[0];
                    ProjectEchoFlush(force:true);
                    changed=true;
                    ImGui.CloseCurrentPopup();
                    break;
                }
            }
        }

        RexImGui.Separator();
        ImGui.SetNextItemWidth(226);
        bool addEnter=RexImGui.InputText("##echosongadd",ref echoSongInput,64,ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        bool addButton=RexImGui.Button("Add",new Vector2(46,0));
        string add=(echoSongInput??string.Empty).Trim();
        if((addEnter||addButton)&&add.Length>0)
        {
            if(!currentProject.EchoSongs.Contains(add,StringComparer.OrdinalIgnoreCase))currentProject.EchoSongs.Add(add);
            cfg.Song=add;
            echoSongInput=string.Empty;
            ProjectEchoFlush(force:true);
            changed=true;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndCombo();
        return changed;
    }

    private static string devEchoLang="eng";

    private static string EchoLanguageName(string code)
    {
        foreach(var lang in ProjectEchoLanguages)if(lang.Code.Equals(code,StringComparison.OrdinalIgnoreCase))return lang.Name;
        return "English";
    }

    private static string EchoLanguageText(ProjectEchoSettings cfg,string lang)
        =>lang.Equals("eng",StringComparison.OrdinalIgnoreCase)?cfg.Conversation??string.Empty:(cfg.LanguageConversations.TryGetValue(lang,out string t)?t:string.Empty);

    private static void EchoSetLanguageText(ProjectEchoSettings cfg,string lang,string text)
    {
        if(lang.Equals("eng",StringComparison.OrdinalIgnoreCase)){cfg.Conversation=text;return;}
        if(string.IsNullOrWhiteSpace(text))cfg.LanguageConversations.Remove(lang);else cfg.LanguageConversations[lang]=text;
    }

    private static string EchoLanguageStatus(ProjectEchoSettings cfg,string lang)
    {
        if(!string.IsNullOrWhiteSpace(EchoLanguageText(cfg,lang)))return string.Empty;
        if(!string.IsNullOrWhiteSpace(cfg.Conversation))return "empty - English will be used instead";
        foreach(var l in ProjectEchoLanguages)
        {
            if(l.Code.Equals(lang,StringComparison.OrdinalIgnoreCase)||l.Code.Equals("eng",StringComparison.OrdinalIgnoreCase))continue;
            if(cfg.LanguageConversations.TryGetValue(l.Code,out string t)&&!string.IsNullOrWhiteSpace(t))return "empty - "+l.Name+" will be used instead";
        }
        return string.Empty;
    }

    private static string ProjectEchoRelPath(RexProject p,string path)
    {
        if(string.IsNullOrWhiteSpace(path))return string.Empty;
        try
        {
            string root=p?.Root??string.Empty;
            string full=Path.GetFullPath(path);
            if(root.Length>0){string r=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;if(full.StartsWith(r,StringComparison.OrdinalIgnoreCase))return full[r.Length..].Replace(Path.DirectorySeparatorChar,'/');}
            return full;
        }
        catch{return path;}
    }
}
