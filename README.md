# ByteRecorder

Gravador de tela para Windows 10/11 feito para criadores de conteúdo. Leve, portátil (um único `.exe`) e pensado para não travar em PC fraco.

## Baixar

**[Baixe o ByteRecorder.exe na página de Releases](https://github.com/CanalM7Dicas/byterecorder-pro/releases/latest)** e execute. Não precisa instalar.

O programa não é assinado digitalmente, então o Windows pode mostrar "O Windows protegeu o seu PC" na primeira vez. Se você confia no arquivo, clique em **Mais informações** e depois em **Executar assim mesmo**.

## Recursos

- Grava a tela inteira ou uma janela, com captura pela GPU (Windows Graphics Capture)
- Encoder H.264 da placa de vídeo, com plano B em software; saída em MP4
- Áudio do PC e microfone, com ganho separado em dB
- FPS, bitrate, resolução de saída e escolha do monitor
- Enquadramento para telas esticadas (esticar, manter proporção ou cortar)
- Ferramentas: zoom suave que segue o mouse, sombra azul no cursor, anel de clique e marcador
- Aviso na tela quando o zoom ou o marcador está ligado, sem aparecer no vídeo
- Modo jogo: desliga as ferramentas quando há um jogo em tela cheia em foco

## Atalhos (podem ser trocados no programa)

| Tecla | Ação |
| --- | --- |
| F9 | Iniciar gravação |
| F10 | Pausar / continuar |
| F11 | Finalizar |
| Ctrl esquerdo | Ligar / desligar zoom |
| Tab | Ligar / desligar marcador |

Os atalhos funcionam por meio de um gancho global de teclado e mouse do Windows. Nada do que você digita é guardado ou enviado.

## Limitações

- Webcam e gravação de área ainda não existem.
- Alguns antivírus ou anti-cheats podem estranhar o gancho de teclado.

## Compilar

Requer o .NET 8 SDK.

```
cd src/ByteRecorder
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../../dist
```

Status: beta. Todos os direitos reservados.
