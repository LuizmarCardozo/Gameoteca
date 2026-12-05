using CommunityToolkit.Mvvm.ComponentModel;
using Gameoteca.Services;
using System;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Gameoteca.Models
{
    public partial class GameItem : ObservableObject
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        [ObservableProperty]
        private string _title = "";

        // Continua sendo usado como "caminho base" (exe / url / lnk)
        [ObservableProperty]
        private string _filePath = "";

        [ObservableProperty]
        private string? _plataform = "PC";

        [ObservableProperty]
        private Guid? _emulatorId;

        // Caminho da imagem de capa
        [ObservableProperty]
        private string? _imagePath;

        // Capa JÁ DECODIFICADA e reduzida, usada pelo card do jogo.
        // O card faz o binding com IsAsync=True: o WPF chama este getter numa thread de SEGUNDO PLANO,
        // então decodificar centenas de capas não trava a janela (ela abre na hora e as capas vão
        // aparecendo). Por isso o resultado precisa ser "congelado" (feito no CoverLoader).
        //
        // [JsonIgnore] é ESSENCIAL: sem ele o System.Text.Json tentaria gravar a imagem dentro do
        // library.json (é uma propriedade pública), o que quebraria o salvamento e incharia o arquivo.
        [JsonIgnore]
        public ImageSource? CoverImage => CoverLoader.Load(ImagePath);

        // Quando o caminho da capa muda, avisa a tela para recarregar a imagem.
        partial void OnImagePathChanged(string? value) => OnPropertyChanged(nameof(CoverImage));

        // ✅ NOVO: indica que esse item é um atalho (Steam/Epic/URL/lnk)
        [ObservableProperty]
        private bool _isShortcut;

        // ✅ NOVO: para .url (atalho da Internet) a gente salva o URI real aqui
        // Ex.: steam://rungameid/123456  ou  com.epicgames.launcher://apps/...
        [ObservableProperty]
        private string? _launchUri;
    }
}
