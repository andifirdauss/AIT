namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    public void ThrowIfBlocked(string model)
    {
        var health = Get(model);
        if (health.Status is "checking" or "login" or "cooldown") throw Blocked(model, health);
    }
}
