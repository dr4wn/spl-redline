using Microsoft.Extensions.Configuration;
using SplRedline.Core.Workflow;
using SplRedline.Web.Pages;

namespace SplRedline.Tests;

public class DashboardTests
{
    [Theory]
    [InlineData(null, 7)]
    [InlineData("2", 2)]
    public void Overdue_begins_at_the_elapsed_day_boundary(string? setting, int days)
    {
        var config = new ConfigurationManager();
        if (setting != null) config["Dashboard:OverdueDays"] = setting;
        var page = new DashboardModel(new WorkflowStore(""), config);
        var change = new OpenChange(1, "Test", "Label", "Author", page.Now.AddDays(-days), false, "Draft");
        Assert.True(page.Overdue(change));
        Assert.False(page.Overdue(change with { CreatedUtc = change.CreatedUtc.AddTicks(1) }));
    }
}
