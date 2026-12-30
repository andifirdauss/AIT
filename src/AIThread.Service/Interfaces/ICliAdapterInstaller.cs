using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

// The executable owns the bundled CLI plugins. Full AIT never opts the user into delegation or repairs modified files.
public interface ICliAdapterInstaller
{
    CliAdapterStatusDto Inspect(string cli);
    CliAdapterStatusDto Activate(string cli);
}
