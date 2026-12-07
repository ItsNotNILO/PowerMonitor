namespace PowerMonitor.Core.Abstractions;

/// <summary>Fonte de potência que guarda o motivo da última leitura que falhou (mostrado no botão Testar leitura).</summary>
public interface IPowerSourceDiagnostics
{
    string? LastError { get; }
}
