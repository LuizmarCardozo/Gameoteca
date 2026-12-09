using Gameoteca.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Gameoteca.Services
{
    public class ScanService
    {
        // Mantido para compatibilidade: quem já chamava Scan(mapping) continua funcionando.
        public IEnumerable<GameItem> Scan(FolderMapping mapping)
            => Scan(mapping.FolderPath, mapping.Extensions, mapping.Plataform, mapping.EmulatorId);

        // Versão que recebe só dados simples (texto, lista, Guid) em vez do objeto FolderMapping.
        // Assim ela pode rodar em segundo plano com segurança: não toca em nada ligado à interface.
        public IEnumerable<GameItem> Scan(string folderPath, IEnumerable<string> extensions, string? platform, Guid? emulatorId)
        {
            if (!Directory.Exists(folderPath))
                yield break;

            var extSet = new HashSet<string>(
                extensions.Select(e => e.StartsWith(".") ? e.ToLowerInvariant() : "." + e.ToLowerInvariant())
            );

            // EnumerationOptions no lugar de SearchOption.AllDirectories, por dois motivos:
            //  - IgnoreInaccessible: uma subpasta sem permissão (ex.: "System Volume Information") lançava
            //    UnauthorizedAccessException e a varredura inteira falhava na metade.
            //  - Menos alocações: a API moderna enumera direto, sem criar tantos objetos temporários
            //    (importante com pouca RAM e muitos arquivos).
            // AttributesToSkip = None mantém o comportamento antigo de também enxergar arquivos ocultos.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.None
            };

            foreach (var file in Directory.EnumerateFiles(folderPath, "*", options))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (!extSet.Contains(ext)) continue;

                yield return new GameItem
                {
                    Title = Path.GetFileNameWithoutExtension(file),
                    FilePath = file,
                    Plataform = platform,
                    EmulatorId = emulatorId
                };
            }
        }
    }
}
