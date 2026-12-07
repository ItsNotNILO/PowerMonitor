namespace PowerMonitor.Core.Abstractions;

/// <summary>
/// Fonte de tomada que consegue mandar um comando "bruto" à tomada e devolver a resposta JSON como veio. Só o diagnóstico do
/// histórico de energia usa isto (nada é gravado): hoje só a tomada Tapo lida pela biblioteca KasaTapoClient implementa.
/// </summary>
public interface IRawQuerySource
{
    /// <summary>Manda <paramref name="method"/> (com <paramref name="parameters"/>, se houver) e devolve a resposta JSON crua da tomada.</summary>
    Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default);
}
