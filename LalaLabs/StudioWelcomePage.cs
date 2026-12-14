using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static readonly (string Heading, string Detail, FontAwesomeIcon Icon)[] StudioScenes =
    [
        ("Make it fit", "Convert emotes to Lalafell.\nAdjust poses and bone movement.", FontAwesomeIcon.Bone),
        ("Give it personality", "Build expressions, create lip sync and add tail movement.", FontAwesomeIcon.Smile),
        ("Set the scene", "Attach effects, resize VFX and adjust audio.", FontAwesomeIcon.Magic),
        ("Make it yours", "Create mods from vanilla emotes.\nOrganise your Quick Emotes.", FontAwesomeIcon.ThLarge),
    ];

    private void DrawStudioWelcome()
    {
        ImGui.SetScrollY(0);
        var room=Vector2.Max(Vector2.One,ImGui.GetContentRegionAvail()-new Vector2(18,6)*Scale);
        const float height=506;
        var s=Math.Min(Scale*1.1f,Math.Min(room.X/320,room.Y/height));
        var start=ImGui.GetCursorScreenPos()+new Vector2((room.X-320*s)/2,Math.Max(0,(room.Y-height*s)/2));
        var draw=ImGui.GetWindowDrawList();
        Vector2 At(float x,float y)=>start+new Vector2(x,y)*s;
        uint Color(Vector4 c)=>ImGui.GetColorU32(c);
        var white=new Vector4(.93f,.96f,.99f,1);
        void Text(string text,float y,float size,Vector4 colour,bool bold=false,float x=160,bool centered=true)
        {
            using var font=(size>=35?fonts?.Wordmark:size>=20?fonts?.StudioTitle:bold?fonts?.StudioFeature:fonts?.Body)?.Push();
            var ratio=size*s/ImGui.GetFontSize();
            var p=At(x,y);if(centered)p.X-=ImGui.CalcTextSize(text).X*ratio/2;
            draw.AddText(ImGui.GetFont(),size*s,SnapToPixel(p),Color(colour),text);
        }
        if(IntroductionFeatureTime>=6&&!PromptOpen)
        {
            introductionScene=(introductionScene+1)%StudioScenes.Length;
            introductionFeatureAt=ImGui.GetTime();
        }
        var reveal=Math.Clamp((float)IntroductionElapsed/.65f,0,1);
        draw.AddRectFilled(At(82,4),At(238,32),Color(Accent with { W=.055f }),14*s);
        draw.AddRect(At(82,4),At(238,32),Color(Accent with { W=.70f }),14*s);
        Text("I N T R O D U C I N G  V 3",12,11,Accent,true);
        Text("LalaLabs",36,44,white);
        Text("Lala Emote Studio",80,25,Accent,true);
        Text("LalaLabs has grown!",112,15,white with { W=.82f });

        var heroStart=At(0,140);var heroSize=new Vector2(320,170)*s;
        draw.PushClipRect(heroStart,heroStart+heroSize,true);
        try
        {
            // Keep all splash artwork in the page draw list so other windows occlude it.
            for(var layer=14;layer>=1;layer--)
                StudioEllipse(At(160,225),new Vector2(30+layer*7,18+layer*4)*s,Accent with { W=.012f*reveal });
            for(var line=0;line<11;line++)
            {
                var x=40+line*24;
                var opacity=(1-Math.Abs(x-160)/145f)*.09f*reveal;
                draw.AddLine(At(x,147),At(x,298),Color(Accent with { W=opacity }),s);
                if(line<7)draw.AddLine(At(28,150+line*24),At(292,150+line*24),Color(Accent with { W=.04f*reveal }),s);
            }
            var origin=At(160,144);
            DrawStudioOrbitTrails(origin,s);
            DrawMascotArt(MascotExpression.Introduction,origin,1.08f*s,false,false,appearance:new(),studio:true);
            DrawStudioOrbits(origin,s);
        }
        finally { draw.PopClipRect(); }
        Text("Do even more with V3",315,15,white with { W=.78f });

        var scene=StudioScenes[introductionScene];
        var fade=.55f+.45f*Math.Clamp(IntroductionFeatureTime/.4f,0,1);
        var cardTop=At(2,337);var cardBottom=At(318,417);
        draw.AddRectFilled(cardTop,cardBottom,Color(ThemeColor(.075f,.14f,.20f)),11*s);
        draw.PushClipRect(cardTop,cardBottom,true);
        draw.AddRectFilledMultiColor(cardTop+Vector2.One*s,cardBottom-Vector2.One*s,
            Color(Accent with { W=.065f }),Color(Accent with { W=.01f }),Color(Accent with { W=0 }),Color(Accent with { W=.01f }));
        draw.PopClipRect();
        draw.AddRect(cardTop,cardBottom,Color(Accent with { W=.72f }),11*s,ImDrawFlags.None,1.2f*s);
        DrawStudioFeatureIcon(introductionScene,At(34,377),s,fade);
        draw.AddLine(At(65,350),At(65,405),Color(Accent with { W=.38f }),s);
        Text(scene.Heading,350,18,white with { W=fade },true,77,false);
        using(fonts?.Body.Push())
            IntroductionText(scene.Detail,At(77,377),228*s,white with { W=.76f*fade },13*s/ImGui.GetFontSize());

        for(var i=0;i<StudioScenes.Length;i++)
        {
            var p=At(116+i*24,423);ImGui.SetCursorScreenPos(p);
            if(ImGui.InvisibleButton($"##studio-scene-{i}",new Vector2(24,22)*s))SelectStudioScene(i);
            var active=i==introductionScene;var colour=active||ImGui.IsItemHovered()?Accent:Muted with { W=.4f };
            if(active)draw.AddRectFilled(p+new Vector2(5,9)*s,p+new Vector2(19,14)*s,Color(colour),3*s);
            else draw.AddCircleFilled(p+new Vector2(12,11.5f)*s,2.7f*s,Color(colour));
            if(ImGui.IsItemHovered())ShowTooltip(StudioScenes[i].Heading);
        }
        foreach(var direction in new[]{-1,1})
        {
            var p=At(direction<0?80:216,423);ImGui.SetCursorScreenPos(p);
            if(ImGui.InvisibleButton($"##studio-next-{direction}",new Vector2(24,22)*s))SelectStudioScene((introductionScene+direction+StudioScenes.Length)%StudioScenes.Length);
            IntroductionGlyph(direction<0?FontAwesomeIcon.ChevronLeft:FontAwesomeIcon.ChevronRight,p+new Vector2(12,11)*s,ImGui.IsItemHovered()?Accent:Muted,s/Scale);
        }
        var buttonTop=At(10,456);var buttonSize=new Vector2(300,40)*s;
        ImGui.SetCursorScreenPos(buttonTop);
        ImGui.BeginDisabled(introductionWrite is not null || settingsWrite is not null);
        try
        {
            if(ImGui.InvisibleButton("##studio-enter",buttonSize))
                Run(()=>SaveIntroduction(IntroductionSetup.EnterStudio(playbackSettings),completingSetup:false));
            var hover=ImGui.IsItemHovered();
            var fill=hover?Vector4.Lerp(Accent,Vector4.One,.20f):Accent;
            draw.AddRectFilled(buttonTop,buttonTop+buttonSize,Color(fill),10*s);
            draw.PushClipRect(buttonTop+new Vector2(2*s),buttonTop+buttonSize-new Vector2(2*s),true);
            draw.AddRectFilledMultiColor(buttonTop,buttonTop+buttonSize,Color(Vector4.One with { W=.2f }),Color(Vector4.One with { W=.03f }),0,0);
            draw.PopClipRect();
            draw.AddRect(buttonTop,buttonTop+buttonSize,Color(Vector4.Lerp(Accent,Vector4.One,.55f)),10*s,ImDrawFlags.None,1.2f*s);
            Text(introductionWrite is not null?"Saving…":"Enter the studio",467,18,Ink,true,149);
            IntroductionGlyph(FontAwesomeIcon.ArrowRight,At(244,476),Ink,1.25f*s/Scale);
            if(hover)ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        finally { ImGui.EndDisabled(); }
        ImGui.SetCursorScreenPos(start+new Vector2(0,height*s));ImGui.Dummy(Vector2.Zero);
    }

    private void SelectStudioScene(int scene)
    {
        introductionScene=scene;
        introductionFeatureAt=ImGui.GetTime();
    }

    private void DrawStudioWindowControls(Vector2 position,Vector2 size)
    {
        // Reuse normal window dragging and controls without reserving a header.
        ImGui.SetCursorScreenPos(position + new Vector2(2));
        ImGui.InvisibleButton("##studio-window-drag",new Vector2(Math.Max(1,size.X-90*Scale),36*Scale));
        if(ImGui.IsItemActivated())
        {
            chromeDragging=false;
            chromeDragStart=(ImGui.GetMousePos(),position);
        }
        if(ImGui.IsItemActive()&&ImGui.IsMouseDragging(ImGuiMouseButton.Left))chromeDragging=true;
        if(!ImGui.IsItemActive()&&!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            chromeDragStart=null;
            chromeDragging=false;
        }
        if(DrawChromeButton("Minimise LalaLabs##studio-minimise",FontAwesomeIcon.Minus,
            position+new Vector2(size.X-75*Scale,11*Scale)))MinimiseToDock();
        if(ImGui.IsItemHovered())ShowTooltip("Minimise to edge");
        if(DrawChromeButton("Close LalaLabs##studio-close",FontAwesomeIcon.Times,
            position+new Vector2(size.X-42*Scale,11*Scale)))visible=false;
        if(ImGui.IsItemHovered())ShowTooltip("Close LalaLabs");
    }

    private void DrawStudioOrbits(Vector2 origin,float scale)
    {
        var draw=ImGui.GetWindowDrawList();
        var time=IntroductionFeatureTime;
        var alpha=Math.Clamp((float)(IntroductionElapsed-.5)/.8f,0,1);
        var icons=new[]{FontAwesomeIcon.Music,FontAwesomeIcon.Bone,FontAwesomeIcon.Smile,FontAwesomeIcon.Magic};
        var coordinates=new[]{new Vector2(-106,31),new Vector2(-117,99),new Vector2(108,35),new Vector2(117,104)};
        for(var i=0;i<coordinates.Length;i++)
        {
            var p=origin+(coordinates[i]+new Vector2(MathF.Sin(time*.65f+i)*2,MathF.Sin(time*1.2f+i)*3))*scale;
            var angle=(i%2==0?-.16f:.14f)+MathF.Sin(time*.5f+i)*.025f;
            Vector2 Point(float x,float y)=>p+new Vector2(x*MathF.Cos(angle)-y*MathF.Sin(angle),x*MathF.Sin(angle)+y*MathF.Cos(angle))*scale;
            void Outline(float expand)
            {
                var half=18+expand;var radius=5f;
                for(var corner=0;corner<4;corner++)
                {
                    var center=corner switch {0=>new Vector2(half-radius,-half+radius),1=>new Vector2(half-radius,half-radius),2=>new Vector2(-half+radius,half-radius),_=>new Vector2(-half+radius,-half+radius)};
                    for(var step=0;step<=5;step++)
                    {
                        var a=-MathF.PI/2+corner*MathF.PI/2+step*MathF.PI/10;
                        draw.PathLineTo(Point(center.X+MathF.Cos(a)*radius,center.Y+MathF.Sin(a)*radius));
                    }
                }
            }
            Outline(2);draw.PathStroke(ImGui.GetColorU32(Accent with { W=alpha*.055f }),ImDrawFlags.Closed,4*scale);
            Outline(0);draw.PathFillConvex(ImGui.GetColorU32(ThemeColor(.065f,.14f,.21f,alpha*.97f)));
            Outline(0);draw.PathStroke(ImGui.GetColorU32(Accent with { W=alpha*.85f }),ImDrawFlags.Closed,scale);
            IntroductionGlyph(icons[i],p,Accent with { W=alpha*.95f },1.75f*scale/Scale);
        }
        for(var i=0;i<4;i++)
        {
            var a=time*.3f+i*MathF.PI/2;
            var p=origin+new Vector2(MathF.Cos(a)*132,72+MathF.Sin(a)*51)*scale;
            var r=(1.5f+.6f*MathF.Sin(time*2+i))*scale;
            draw.AddQuadFilled(p-new Vector2(0,r),p+new Vector2(r*.6f,0),p+new Vector2(0,r),p-new Vector2(r*.6f,0),ImGui.GetColorU32(Accent with { W=alpha*.55f }));
        }
    }

    private void StudioEllipse(Vector2 center,Vector2 radius,Vector4 colour,bool outline=false,float thickness=1)
    {
        var draw=ImGui.GetWindowDrawList();
        for(var step=0;step<48;step++)
        {
            var angle=step*MathF.Tau/48;
            draw.PathLineTo(center+new Vector2(MathF.Cos(angle)*radius.X,MathF.Sin(angle)*radius.Y));
        }
        if(outline)draw.PathStroke(ImGui.GetColorU32(colour),ImDrawFlags.Closed,thickness);
        else draw.PathFillConvex(ImGui.GetColorU32(colour));
    }

    private void DrawStudioPlatform(Vector2 origin,float scale)
    {
        var draw=ImGui.GetWindowDrawList();
        Vector2 At(float x,float y)=>origin+new Vector2(x,y)*scale;
        // A shallow illuminated plinth rather than the homepage's thin bar.
        for(var layer=9;layer>=1;layer--)
            StudioEllipse(At(0,143),new Vector2(69+layer*3,5+layer*1.3f)*scale,Accent with { W=.018f });
        StudioEllipse(At(0,141),new Vector2(81,8)*scale,ThemeColor(.035f,.085f,.14f));
        draw.AddRectFilled(At(-81,132),At(81,141),ImGui.GetColorU32(ThemeColor(.065f,.15f,.24f)));
        StudioEllipse(At(0,132),new Vector2(81,8)*scale,ThemeColor(.10f,.24f,.34f));
        StudioEllipse(At(0,132),new Vector2(75,5.5f)*scale,Accent with { W=.16f });
        for(var glow=3;glow>=1;glow--)
            StudioEllipse(At(0,132),new Vector2(79,7)*scale,Accent with { W=.10f },true,(1+glow*2)*scale);
        StudioEllipse(At(0,132),new Vector2(79,7)*scale,Vector4.Lerp(Accent,Vector4.One,.30f),true,1.4f*scale);
        draw.AddLine(At(-51,146),At(51,146),ImGui.GetColorU32(Accent with { W=.25f }),2*scale);
    }

    private void DrawStudioOrbitTrails(Vector2 origin,float scale)
    {
        var draw=ImGui.GetWindowDrawList();var time=IntroductionFeatureTime;
        var alpha=Math.Clamp((float)IntroductionElapsed,0,1);
        for(var trail=0;trail<2;trail++)
        {
            for(var segment=0;segment<=64;segment++)
            {
                var a=segment*MathF.Tau/64;
                var p=new Vector2(MathF.Cos(a)*143,74+MathF.Sin(a)*55);
                p.Y+=p.X*(trail==0?.16f:-.16f);
                draw.PathLineTo(origin+p*scale);
            }
            draw.PathStroke(ImGui.GetColorU32(Accent with { W=alpha*(trail==0?.25f:.10f) }),ImDrawFlags.Closed,scale);
            for(var star=0;star<3;star++)
            {
                var a=time*.12f+star*MathF.Tau/3+trail;
                var p=new Vector2(MathF.Cos(a)*143,74+MathF.Sin(a)*55);p.Y+=p.X*(trail==0?.16f:-.16f);
                var center=origin+p*scale;
                draw.AddCircleFilled(center,2*scale,ImGui.GetColorU32(Accent with { W=.9f*alpha }));
            }
        }
    }

    private void DrawStudioFeatureIcon(int scene,Vector2 center,float scale,float alpha)
    {
        var draw=ImGui.GetWindowDrawList();
        if(scene!=1)
        {
            IntroductionGlyph(StudioScenes[scene].Icon,center,Accent with { W=alpha },2.7f*scale/Scale);
            return;
        }
        // The personality card uses a larger smiling face, matching the showcase artwork.
        var colour=ImGui.GetColorU32(Accent with { W=alpha });
        draw.AddCircle(center,18*scale,colour,40,1.8f*scale);
        foreach(var side in new[]{-1,1})
        {
            var eye=center+new Vector2(side*6,-3)*scale;
            draw.AddBezierCubic(eye+new Vector2(-3,1)*scale,eye+new Vector2(-2,-3)*scale,eye+new Vector2(2,-3)*scale,eye+new Vector2(3,1)*scale,colour,1.8f*scale);
        }
        var mouth=center+new Vector2(0,6)*scale;
        draw.AddBezierCubic(mouth+new Vector2(-6,-1)*scale,mouth+new Vector2(-4,7)*scale,mouth+new Vector2(4,7)*scale,mouth+new Vector2(6,-1)*scale,colour,2.6f*scale);
        for(var i=0;i<3;i++)
        {
            var a=-1.15f+i*.35f;
            draw.AddLine(center+new Vector2(MathF.Cos(a),MathF.Sin(a))*24*scale,center+new Vector2(MathF.Cos(a),MathF.Sin(a))*29*scale,colour,2*scale);
        }
    }
}
