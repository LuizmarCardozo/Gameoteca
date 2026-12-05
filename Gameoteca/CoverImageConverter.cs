using Gameoteca.Services;
using System;
using System.Globalization;
using System.Windows.Data;

namespace Gameoteca
{
    /// <summary>
    /// Converte o caminho de uma capa (string) em imagem reduzida, para uso em bindings (ex.: emuladores).
    /// A lógica de verdade está no CoverLoader; os cards de jogos usam GameItem.CoverImage (assíncrono).
    ///
    /// Por que reduzir? No binding simples (Source="{Binding ImagePath}") o WPF decodifica a imagem em
    /// TAMANHO ORIGINAL: uma capa de 1000x1500 vira ~6 MB na RAM mesmo aparecendo num card de 160px.
    /// </summary>
    public class CoverImageConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => CoverLoader.Load(value as string);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
