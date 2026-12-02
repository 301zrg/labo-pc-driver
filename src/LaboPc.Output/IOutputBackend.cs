using LaboPc.Core;

namespace LaboPc.Output;

public interface IOutputBackend : IDisposable
{
    string BackendName { get; }
    void Write(OutputState state);
}
