using Gameoteca.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace Gameoteca
{
    /// <summary>
    /// Converte o caminho de uma capa (string) em uma imagem JÁ REDUZIDA para o tamanho do card.
    ///
    /// Por que isso importa: no binding simples (Source="{Binding ImagePath}") o WPF decodifica a imagem
    /// em TAMANHO ORIGINAL. Uma capa de 1000x1500 vira ~6 MB na RAM, mesmo aparecendo num card de 160px.
    /// Como a lista de jogos não é virtualizada (todos os cards existem ao mesmo tempo), 300 jogos
    /// chegavam a ~1,8 GB: inviável num PC de 2 GB. Decodificando já na largura do card, o custo por
    /// capa cai para uma fração disso.
    /// </summary>
    public class CoverImageConverter : IValueConverter
    {
        // Cache com referência FRACA: se a capa já foi carregada e ainda está viva na memória, reaproveitamos
        // (ex.: ao trocar de aba e voltar, a lista é recriada). Como é fraca, o coletor de lixo pode
        // descartar as capas que ninguém mais usa; o cache nunca "segura" memória sozinho.
        // Só é acessado pela thread da UI (bindings), então não precisa de lock.
        private static readonly Dictionary<string, WeakReference<BitmapImage>> Cache = new(StringComparer.OrdinalIgnoreCase);

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var path = value as string;
            if (string.IsNullOrWhiteSpace(path)) return null;

            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;

                int width = PerformanceProfile.CoverDecodeWidth;

                // A chave inclui largura e data de modificação: se o modo mudar ou a imagem for
                // substituída por outra no mesmo caminho, não reaproveitamos uma versão velha.
                string key = $"{path}|{width}|{info.LastWriteTimeUtc.Ticks}";

                if (Cache.TryGetValue(key, out var weak) && weak.TryGetTarget(out var cached))
                    return cached;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(info.FullName, UriKind.Absolute);

                // O ponto central: o decodificador já entrega a imagem no tamanho pedido (a altura
                // acompanha a proporção), sem nunca materializar a versão grande na memória.
                bitmap.DecodePixelWidth = width;

                // OnLoad: lê o arquivo inteiro e FECHA o arquivo logo em seguida. Sem isso o arquivo ficaria
                // aberto/bloqueado enquanto a imagem existisse (impedindo trocar ou apagar a capa).
                bitmap.CacheOption = BitmapCacheOption.OnLoad;

                // Ignora o perfil de cor embutido: um passo de conversão a menos por imagem (CPU) e
                // nenhuma diferença perceptível numa miniatura de capa.
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;

                bitmap.EndInit();

                // Freeze: torna a imagem imutável. O WPF então a compartilha entre threads e evita
                // o custo de monitorar alterações; é uma economia gratuita de memória e CPU.
                bitmap.Freeze();

                PruneCacheIfNeeded();
                Cache[key] = new WeakReference<BitmapImage>(bitmap);
                return bitmap;
            }
            catch (Exception)
            {
                // Capa corrompida/ilegível: mostra o ícone padrão (🎮) em vez de derrubar a tela.
                return null;
            }
        }

        // Remove do dicionário as entradas cujas imagens já foram coletadas (as WeakReference "mortas"),
        // para o próprio dicionário não crescer indefinidamente.
        private static void PruneCacheIfNeeded()
        {
            if (Cache.Count < 512 || Cache.Count % 128 != 0) return;

            var dead = new List<string>();
            foreach (var pair in Cache)
            {
                if (!pair.Value.TryGetTarget(out _))
                    dead.Add(pair.Key);
            }
            foreach (var key in dead)
                Cache.Remove(key);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
