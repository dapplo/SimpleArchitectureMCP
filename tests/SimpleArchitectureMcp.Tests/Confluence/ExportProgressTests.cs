using ModelContextProtocol;
using SimpleArchitectureMcp.Server.Core.Tools;
using SimpleArchitectureMcp.Server.Modules.Confluence;

namespace SimpleArchitectureMcp.Tests.Confluence;

public class ExportProgressTests
{
    [Fact]
    public void Notifications_only_ever_increase_and_keep_their_order()
    {
        var sent = new List<ProgressNotificationValue>();
        var progress = ConfluenceTools.Notifications(new Collect(sent.Add))!;

        progress.Report(new WorkProgress(0, 1, "listing pages: 1 found"));
        progress.Report(new WorkProgress(0, 3, "listing pages: 3 found"));
        progress.Report(new WorkProgress(1, 3, "Root"));
        progress.Report(new WorkProgress(3, 3, "Child B"));   // Child A was not readable
        progress.Report(new WorkProgress(2, 3, "late"));

        Assert.Equal([0f, 1f, 3f], sent.Select(s => s.Progress));
        Assert.Equal(["listing pages: 1 found", "Root", "Child B"], sent.Select(s => s.Message));
    }

    [Fact]
    public void No_progress_token_means_no_notifications() => Assert.Null(ConfluenceTools.Notifications(null));

    private sealed class Collect(Action<ProgressNotificationValue> add) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => add(value);
    }
}
