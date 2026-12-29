# Rithm Lab para Windows

Editor de estilos Yamaha e MIDI com piano roll, arranjo multipista e integração com o teclado PSR-SX600.

![Plataforma](https://img.shields.io/badge/plataforma-Windows%20x64-0078D6?logo=windows)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)
![MIDI](https://img.shields.io/badge/formato-MIDI%20%7C%20STY-2878A5)

Aplicativo desktop nativo para abrir, editar, reproduzir e criar arquivos `.sty`, `.mid` e `.midi`.

> Projeto independente, sem afiliação oficial com a Yamaha ou com o One Man Band.

## Sumário

- [Recursos](#recursos)
- [Instalação e build](#instalação-e-build)
- [Início rápido](#início-rápido)
- [Arquivos e novos ritmos](#arquivos-e-novos-ritmos)
- [Arranjo](#arranjo)
- [Reprodução](#reprodução)
- [Piano roll](#piano-roll)
- [Gravação MIDI](#gravação-midi)
- [Timbres e mixer](#timbres-e-mixer)
- [Player MIDI independente](#player-midi-independente)
- [Integração com o PSR-SX600](#integração-com-o-psr-sx600)
- [Medidores e indicadores](#medidores-e-indicadores)
- [Compatibilidade e limitações](#compatibilidade-e-limitações)
- [Referências e créditos](#referências-e-créditos)

## Recursos

- Edição de estilos Yamaha e arquivos MIDI, com canais separados.
- Navegação por seções (Intro, Main, Fill, Break, Ending).
- Piano roll com seleção múltipla, quantização e copiar/colar.
- Criação de ritmos do zero e gravação por teclado externo.
- Mixer com volume, pan, reverb e DSP.
- Reprodução por USB-MIDI.
- Acordes ACMP com transposição em tempo real (CASM Ctb2).

## Instalação e build

### Requisitos

- Windows x64
- SDK do .NET 8 (para compilar)
- Inno Setup 6 (somente para gerar o instalador)

### Compilar

```powershell
dotnet build RithmLab.csproj -c Release
```

Saída: `bin\Release\net8.0-windows\RithmLab.exe`

### Testar

```powershell
.\bin\Release\net8.0-windows\RithmLab.exe --self-test
.\bin\Release\net8.0-windows\RithmLab.exe --midi-player-self-test
```

### Gerar o instalador

1. Coloque o ícone em `assets\RithmLab.ico`.
2. Execute:

```powershell
.\installer\build-installer.ps1
```

Saída: `dist\installer\RithmLab-Setup-1.0.0-x64.exe`

O aplicativo é autocontido. A instalação é por usuário, não exige administrador, cria atalho no menu Iniciar e oferece atalho na área de trabalho.

## Início rápido

1. Conecte a porta **USB TO HOST** do SX600 ao computador.
2. Abra o Rithm Lab.
3. Em **Saída MIDI**, selecione `Digital Keyboard-1` (se necessário, teste `Digital Keyboard-2`).
4. Abra um arquivo em **Arquivo > Abrir**.
5. Selecione uma seção e clique em **Reproduzir**.

Se as portas não aparecerem, confira o cabo e instale ou atualize o driver USB-MIDI Yamaha.

## Arquivos e novos ritmos

O menu **Arquivo** oferece Abrir, Salvar, Salvar como e Recentes (cinco últimos arquivos).

### Novo ritmo

**Arquivo > Novo ritmo** cria um estilo em 4/4, 120 BPM, com os canais 9–16 e sem seções.

### Referência CASM

No primeiro ritmo criado, você pode escolher um `.sty` como referência. Somente os chunks CASM são armazenados (sem notas nem timbres) e reutilizados depois. As regras se aplicam às seções de mesmo nome.

- **Arquivo > Definir referência CASM...** escolhe ou substitui.
- **Remover referência CASM** apaga o modelo.

### Seções

| Ação | Como fazer |
|---|---|
| Criar (com duração em compassos) | **Adicionar**, na lateral |
| Excluir o marcador (o MIDI é mantido) | **Remover** |
| Mudar a duração (mínimo de 1 compasso) | **-1 comp.** / **+1 comp.** |
| Mudar a ordem (o conteúdo acompanha) | **Reorganizar...** |

Ao mudar a duração, as seções seguintes são deslocadas, e notas além do novo limite podem ser encurtadas ou removidas. A reorganização é recusada se as seções não formarem blocos contíguos seguros.

### Fórmula de compasso

**Editar > Compasso**: 2/4, 3/4, 4/4, 6/8, 9/8, 12/8 ou personalizado (numerador de 1 a 32; denominador 1, 2, 4, 8, 16 ou 32).

## Arranjo

### Marcadores reconhecidos

| Seção | Marcadores |
|---|---|
| Intro 1–3 | `SInt`, `SInt2`, `SInt3`, `Intro A`–`Intro C` |
| Main A–D e Fill A–D | Marcadores Yamaha de seção |
| Break | `Break`, `Fill In Break`, `Fill In BA` e, por último, `Fill In BB` |
| Ending 1–3 | `Ending A`–`Ending C`, `Ending 1`–`Ending 3` |

- Nomes específicos têm precedência sobre os genéricos.
- O Fill B continua associado a `BB`, mesmo quando usado para o Break.
- Cópias de um marcador em outras faixas são ignoradas.
- Sem marcadores, o MIDI é exibido completo.

### Faixas

| Canal | Nome | Canal | Nome |
|---|---|---|---|
| 9 | Rhythm 1 | 13 | Chord 2 |
| 10 | Rhythm 2 | 14 | Pad |
| 11 | Bass | 15 | Phrase 1 |
| 12 | Chord 1 | 16 | Phrase 2 |

Cada faixa tem Solo (**S**), Mute (**M**), mini piano roll e controles de VOL, PAN, REVERB e DSP. Use **+ Canal** para exibir outros canais (1–16) e clique na faixa para abrir o editor.

## Reprodução

| Controle | Função |
|---|---|
| Reproduzir/Pausar | Inicia, pausa e retoma (sem pausa durante a gravação) |
| Parar | Interrompe e encerra as notas |
| Gravar/Finalizar | Controla a gravação MIDI |
| Posição | Mostra compasso.tempo.tick |
| Som de tick | Metrônomo na reprodução e na contagem |
| Gravar em looping | Acumula passagens |

- **CANAIS:** "Todos os canais" (respeita Solo e Mute) ou "Canal do piano roll". Abrir um piano roll seleciona a segunda opção.
- **BPM de reprodução:** de 30 a 300, sem alterar o arquivo.
- **Loop:** repete a seção selecionada ou, sem seleção, o arquivo inteiro.
- **Dispositivos:** em **Configuração de áudio**, escolha entrada de áudio, entrada e saída MIDI.

## Piano roll

### Ações principais

| Ação | Comando |
|---|---|
| Adicionar nota | Clique esquerdo em área vazia |
| Remover nota | Clique direito na nota |
| Mover | Arraste o corpo |
| Mudar duração | Arraste uma das bordas |
| Seleção múltipla | Ctrl ou Shift + clique |
| Apagar trecho ou seleção | Delete |
| Marcar trecho | Arraste na régua |
| Copiar / colar | Ctrl+C / Ctrl+V, depois clique no destino |
| Cancelar colagem | Esc |
| Desfazer | Ctrl+Z |

### Ferramentas

- **Grade:** 1/4 a 1/128, tercinas de 1/8 a 1/32 ou livre (1 tick).
- **Velocity (1–127):** altera a seleção ou define o padrão das novas notas.
- **Zoom:** 50% a 200%.
- **Quantizar:** força de 0 a 100%, sobre seleção, trecho ou canal, com opção de ajustar os finais.
- **Duplicar notas:** copia para outra seção e canal, preservando posição, duração e velocity.

A linha vermelha marca o fim da seção. A numeração de compassos reinicia em cada seção.

## Gravação MIDI

1. Selecione a entrada MIDI e a seção.
2. Clique em **Gravar**.
3. Aguarde a contagem de quatro tempos.
4. Toque no teclado. As notas aparecem como prévia.
5. Clique em **Finalizar**.

- Sem loop, a gravação termina no fim da seção.
- Com loop, os takes se acumulam e são reproduzidos nas voltas seguintes.
- Pela barra principal, o destino segue a ordem: canal ativo, último editado, primeiro canal com seção.
- **Parar** interrompe só o acompanhamento; a captura continua.
- Cada gravação é desfeita com um único Ctrl+Z.

## Timbres e mixer

### Timbres

Em **Timbre...**, defina Banco MSB, Banco LSB e Programa, pesquise um dos 128 timbres General MIDI ou use **Capturar do teclado**. Clique em **Aplicar** para salvar e enviar.

Com o piano roll aberto, o teclado toca o canal em edição e o **Local Control** é desativado temporariamente. Teclados que ignoram o CC122 podem continuar tocando a voz local.

### Mixer

| Controle | MIDI | Padrão |
|---|---|---|
| Volume | CC7 | 100 |
| Pan | CC10 | 64 |
| Reverb | CC91 | 40 |
| DSP | CC94 | 0 |

- Os valores padrão só são gravados depois de ajustados.
- Os ajustes vão para o início da seção ou, sem seleção, do arquivo.
- **AUTO** indica automação na seção; o controle fica bloqueado.
- **Aplicar às seções compatíveis** e **Mixer geral** preservam a automação.

## Player MIDI independente

Acesse **MIDI > Abrir reprodutor MIDI...** para tocar um arquivo sem substituir o estilo em edição.

- Visualização de notas caindo, com teclado de 88 teclas.
- Seleção de faixas e timbre General MIDI por faixa.
- BPM ajustável e velocidade de 25% a 200%.
- Zoom e busca pela barra de tempo.

Faixas no mesmo canal precisam usar o mesmo timbre.

## Integração com o PSR-SX600

### Acordes e CASM

- O acorde recebido aparece no cartão **Acorde ACMP** e permanece após o cancelamento.
- Canais com regras CASM Ctb2 são transpostos em tempo real.
- Notas sustentadas são reacionadas na nova altura quando o acorde muda.

### Envio e sincronização

- Bank Select (CC0 e CC32) e Program Change são reaplicados ao iniciar uma seção.
- SysEx do arquivo não é enviado ao teclado.
- Os volumes são enviados ao abrir um estilo, selecionar uma seção ou escolher a saída.
- O CC7 recebido do SX600 é convertido de 0–100 para 0–127. O CC7 editado no aplicativo já usa 0–127.

## Medidores e indicadores

- **Por faixa:** estimativa de atividade MIDI, não de volume acústico.
- **ÁUDIO L/R:** nível RMS da entrada de áudio; sem sinal, usa a atividade MIDI.
- **Teclado MIDI conectado:** fica verde para portas Yamaha, SX600 ou Digital Keyboard.

O som do teclado não volta ao PC pelo MIDI. Conecte a saída de áudio a uma entrada do computador.

## Compatibilidade e limitações

- Aceita MIDI com resolução PPQN dentro de `.sty`.
- Preserva CASM, OTSc, metadados, marcadores, comandos MIDI e SysEx.
- Variantes não suportadas podem ser recusadas ou tocar sem as regras.
- Não converte um MIDI comum em um estilo Yamaha válido.
- Não aciona o acompanhamento automático do SX600.
- Não acessa a memória interna do teclado nem modifica ritmos de fábrica.

> **Atenção:** ritmos exportados antes da inclusão do marcador SFF2 precisam ser recriados ou salvos novamente.

### Editar um ritmo do SX600

1. No teclado, salve o ritmo em um pendrive.
2. Abra o `.sty` no Rithm Lab e edite.
3. Use **Salvar como...** para criar uma cópia.
4. Carregue a cópia no teclado conforme o manual.

## Referências e créditos

- Yamaha PSR-SX600: página do produto e especificações.
- One Man Band: referência de funcionalidades de edição.
- Downloads Yamaha: manuais e softwares.

Yamaha, PSR-SX600 e demais marcas pertencem aos respectivos proprietários.
