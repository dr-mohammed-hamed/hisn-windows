using System.IO.Pipes;

namespace Hisn.Platform.Windows.Gateways;

public interface ISafeIpcPipeFactory
{
    NamedPipeServerStream CreateServerPipe(string pipeName);

    bool IsCallerElevatedAdministrator(NamedPipeServerStream pipe) => false;
}
