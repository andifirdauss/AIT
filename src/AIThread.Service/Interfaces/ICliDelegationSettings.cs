namespace AIThread.Service.Interfaces;

public interface ICliDelegationSettings
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
