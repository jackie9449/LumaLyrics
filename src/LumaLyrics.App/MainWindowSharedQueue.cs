namespace LumaLyrics.App;

public partial class MainWindow
{
    void SharedQueueHandoffStarted()=>NotifyQueueChanged();
    void SharedQueueHandoffCompleted()=>NotifyQueueChanged();
    void NotifyQueueChanged()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke((Action)NotifyQueueChanged);return;}
        if(quitting)return;
        playbackSidebar.SharedQueueInvalidated(false);musicLibrary?.SharedQueueInvalidated(false);
    }
}
