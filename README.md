# ByteRecorder

Gravador de tela para Windows 10/11 feito para criadores de conteúdo. Leve, portátil (um único .exe) e pensado para não travar em PC fraco.

## Recursos
- Captura pela GPU (Windows Graphics Capture) e encoder H.264 de hardware (NVENC/AMD/Intel), com plano B em software
- MP4 com vídeo + áudio do PC e microfone, com ganho separado em dB
- FPS, bitrate, resolução de saída (100/75/50%) e escolha do monitor
- Caixa de ferramentas: zoom suave que segue o mouse, sombra azul no cursor, anel de clique e marcador (riscar na tela)
- Atalhos globais remapeáveis: F9 inicia, F10 pausa, F11 finaliza (zoom: Ctrl esquerdo, marcador: Tab)

## Compilar
Requer o .NET 8 SDK.

```
cd src/ByteRecorder
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../../dist
```

Status: beta, repositório privado. Todos os direitos reservados.
