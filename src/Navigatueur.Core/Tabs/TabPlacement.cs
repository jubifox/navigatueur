namespace Navigatueur.Core.Tabs;

public static class TabPlacement
{
    /// <summary>
    /// Where a tab opened from a link goes: right after the tab it comes from
    /// and the ones already opened from it, so several links opened in a row
    /// stay in the order they were clicked.
    /// </summary>
    /// <param name="openers">For each tab in order, the tab it was opened from, if any.</param>
    public static int AfterOpener(IReadOnlyList<Guid?> openers, int openerIndex, Guid opener)
    {
        var index = openerIndex + 1;
        while (index < openers.Count && openers[index] == opener)
        {
            index++;
        }

        return index;
    }
}
