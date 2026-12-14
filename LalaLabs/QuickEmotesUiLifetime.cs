namespace LalaLabs;

public sealed partial class Plugin
{
    private void RefreshQuickEmotesUi()
    {
        var active=visible&&!docked&&!settingsOpen&&!helpOpen&&!changelogOpen&&!botEditorOpen&&stage is null;
        var list=active&&screen==Screen.QuickEmotes;
        if(!active||screen!=Screen.QuickEmotes&&!(screen==Screen.Review&&quickEntryEditor is {Adding:true}))CloseQuickEntry();
        if(!list){quickCategoryAction=null;quickCategoryName=quickCategoryDestination="";}
        if(!list||PromptOpen){quickDragEntry=null;quickDragActive=false;}
    }
}
