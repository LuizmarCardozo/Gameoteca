using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media.Imaging;

namespace Gameoteca.Services
{
    /// <summary>
    /// Carrega capas do disco já REDUZIDAS ao tamanho do card (poupa muita memória) e com cache.
    ///
    /// É seguro chamar de QUALQUER thread: a imagem devolvida é "congelada" (Freeze), o que a torna
    /// imutável e utilizável entre threads. Isso permite decodificar as capas em segundo plano, sem travar
    /// a janela, o que acelera muito a abertura do app em bibliotecas grandes.
    /// </summary>
    public static class CoverLoader
    {
        // Cache com referência FRACA: se a capa já foi carregada e ainda está viva na memória, reaproveitamos
        // (ex.: ao trocar de aba e voltar, a lista é recriada). Como é fraca, o coletor de lixo pode
        // descartar as capas que ninguém mais usa; o cache nunca "segura" memória sozinho.
        private static readonly Dictionary<string, WeakReference<BitmapImage>> Cache = new(StringComparer.OrdinalIgnoreCase);

        // Várias threads (as decodificações em segundo plano) acessam o dicionário ao mesmo tempo,
        // e Dictionary não é seguro para isso: o lock protege APENAS o acesso ao dicionário. A decodificação
        // (a parte lenta) acontece FORA do lock, para as capas serem carregadas em paralelo.
        private static readonly object CacheLock = new();

        public static BitmapImage? Load(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;

                int width = PerformanceProfile.CoverDecodeWidth;

                // A chave inclui largura e data de modificação: se o modo mudar ou a imagem for
                // substituída por outra no mesmo caminho, não reaproveitamos uma versão velha.
                string key = $"{path}|{width}|{info.LastWriteTimeUtc.Ticks}";

                lock (CacheLock)
                {
                    if (Cache.TryGetValue(key, out var weak) && weak.TryGetTarget(out var cached))
                        return cached;
                }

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

                // Freeze: torna a imagem imutável e compartilhável entre threads (essencial aqui, porque
                // ela é criada numa thread de segundo plano e usada na thread da interface).
                bitmap.Freeze();

                lock (CacheLock)
                {
                    PruneCacheIfNeeded();
                    Cache[key] = new WeakReference<BitmapImage>(bitmap);
                }
                return bitmap;
            }
            catch (Exception)
            {
                // Capa corrompida/ilegível: mostra o ícone padrão (🎮) em vez de derrubar a tela.
                return null;
            }
        }

        // Remove do dicionário as entradas cujas imagens já foram coletadas (as WeakReference "mortas"),
        // para o próprio dicionário não crescer indefinidamente. Chamado já DENTRO do lock.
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
    }
}
