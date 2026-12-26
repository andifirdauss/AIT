namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    public bool IsBlocked(string model) => Get(model).Status is "checking" or "login" or "cooldown";
}
