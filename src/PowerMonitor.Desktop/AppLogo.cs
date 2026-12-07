using System.IO;
using System.Windows.Media.Imaging;

namespace PowerMonitor.Desktop;

/// <summary>Logos do painel: Assets\logo-dark.png (tema escuro, fundo preto) e Assets\logo-light.png (tema claro, fundo branco).</summary>
internal static class AppLogo
{
    /// <summary>Motivo da última falha ao carregar o ícone (aparece no relatório de teste).</summary>
    public static string LastError { get; private set; } = "";

    /// <summary>Ícone da barra de título e da barra de tarefas: ICO escuro no tema escuro, ICO claro no tema claro.</summary>
    public static BitmapFrame? LoadWindowIcon(bool dark)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/PowerMonitor_{(dark ? "Escuro" : "Claro")}.ico", UriKind.Absolute);
            var info = System.Windows.Application.GetResourceStream(uri)
                ?? throw new FileNotFoundException("recurso nao encontrado: " + uri);
            using var stream = info.Stream;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var data = memory.ToArray();

            // O decodificador de .ico do WPF recusa estes arquivos (imagens PNG dentro do .ico). Então lê o diretório do .ico
            // (6 bytes de cabeçalho + 16 por imagem), pega a imagem mais próxima de 32 px e decodifica o PNG direto.
            int count = BitConverter.ToUInt16(data, 4);
            int bestOffset = -1, bestSize = 0, bestDiff = int.MaxValue;
            for (var i = 0; i < count; i++)
            {
                var entry = 6 + 16 * i;
                var width = data[entry] == 0 ? 256 : data[entry];
                var size = BitConverter.ToInt32(data, entry + 8);
                var offset = BitConverter.ToInt32(data, entry + 12);
                var diff = Math.Abs(width - 32);
                if (diff < bestDiff && size > 0 && offset > 0 && offset + size <= data.Length)
                {
                    bestDiff = diff;
                    bestOffset = offset;
                    bestSize = size;
                }
            }
            if (bestOffset < 0) throw new FileFormatException("o .ico não tem imagens");

            using var image = new MemoryStream(data, bestOffset, bestSize);
            var decoder = BitmapDecoder.Create(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (frame.CanFreeze) frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    public static BitmapImage? Load(bool dark)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri($"pack://application:,,,/Assets/logo-{(dark ? "dark" : "light")}.png", UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null; // arquivo ainda não colocado: o painel usa o ícone de raio
        }
    }
}
