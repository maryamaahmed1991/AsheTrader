namespace AsheTrader.Core.Ui;

public readonly record struct OrderStopPresentation(string Label, string Detail)
{
    public static OrderStopPresentation Create(bool supplierStopped, bool recipientStopped) =>
        (supplierStopped, recipientStopped) switch
        {
            (true, true) => new("Finalizing delivery", "Both clients have confirmed they stopped. The supplier is saving the final receipt; confirmed deliveries are retained."),
            (true, false) => new("Waiting for recipient", "The supplier has stopped. The receiving client will pick up the saved stop request when it reconnects. Remaining transfers will not restart."),
            (false, true) => new("Waiting for supplier", "The receiving client has stopped. The supplier will pick up the saved stop request when it reconnects. Remaining transfers will not restart."),
            _ => new("Ending delivery", "The stop request is saved. Each client must confirm it has stopped before the reservation is settled. Remaining transfers will not restart."),
        };
}

public readonly record struct OrderEventPresentation(string Label, bool Issue, bool Success)
{
    public static OrderEventPresentation Create(string kind) => kind switch
    {
        "run-started" => new("Delivery started", false, false),
        "delivery-confirmed" => new("Items delivered", false, true),
        "movement-uncertain" => new("Movement needs checking", true, false),
        "movement-reconciled" => new("Movement checked", true, true),
        "stop-requested" => new("End requested", false, false),
        "stop-bound" => new("Stop instructions saved", false, false),
        "client-stopped" => new("Client stopped", false, true),
        "cancelled" => new("Request cancelled", false, false),
        "settled" => new("Final receipt saved", false, true),
        "attention" or "error" => new("Needs attention", true, false),
        "recovery" or "recovering" => new("Recovering automatically", true, false),
        "recovered" => new("Recovery completed", true, true),
        "working" => new("Delivery continuing", false, false),
        "waiting" => new("Waiting for clients", false, false),
        _ => new("Delivery update", false, false),
    };
}
