namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    public RunPreviewResult BuildRunPreview(SavedTransferJob job) => RunPreviewBuilder.Build(job, Run, AllCharacters().ToArray(), RoutingWorlds().ToArray(),
        id => Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.StackSize ?? 1);
}
