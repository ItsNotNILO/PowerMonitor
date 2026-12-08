namespace PowerMonitor.Core.Models;

/// <summary>Estimado = calculado por software. Medido = lido de uma tomada inteligente (fase 2).</summary>
public enum PowerOrigin { Estimated, Measured }

/// <summary>
/// Detalhamento dos componentes do PC numa leitura. Na origem Estimated vem do estimador; na origem Measured
/// é o breakdown estimado reescalado para o total medido (13.24) — as fatias continuam marcadas "(estimativa)"
/// e o total continua sendo o medido. Null = sem detalhamento (a rosca fica vazia, como antes).
/// ScreenW e ChargeW só existem no modo Notebook (0 no desktop). LossW é a perda na fonte/carregador:
/// parede − (CPU + GPU + resto + tela + carga). Na bateria não há perda de carregador (LossW = 0) e Watts é 0
/// quando o consumo na bateria não entra na conta — o consumo interno fica em InternalWatts, na leitura.
/// </summary>
public sealed record PowerBreakdown(
    double CpuW, string CpuSource,
    double GpuW, string GpuSource,
    double RestW, double LossW,
    double ScreenW = 0, double ChargeW = 0);

/// <summary>
/// "X watts neste instante". É tudo o que o banco de dados e o painel precisam saber.
/// Watts é sempre o consumo na tomada (parede). No modo Notebook, OnBattery diz que o notebook estava na bateria
/// naquele instante e InternalWatts é o consumo interno em corrente contínua (CPU + GPU + resto + tela), que
/// continua existindo mesmo quando Watts é 0. IsPartial avisa que algum dado do cálculo não foi informado
/// (brilho ou taxa de carga/descarga) e a leitura usou só o cálculo por software, sem inventar o valor.
/// </summary>
public sealed record PowerReading(
    DateTime Timestamp, double Watts, PowerOrigin Origin, PowerBreakdown? Breakdown = null,
    bool OnBattery = false, double? InternalWatts = null, bool IsPartial = false);
