namespace ShareFileWatch;

internal sealed class WindowsTrialProjectStore : ITrialProjectStore
{
    public TrialProject Open(string resultPath) => TrialSheetFiles.Open(resultPath);
    public void Save(TrialProject project) => TrialSheetFiles.Save(project);
    public void Publish(TrialProject project) => TrialSheetFiles.Publish(project);
}
