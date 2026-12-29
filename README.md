# 🎹 Rithm Lab

> Editor de estilos Yamaha e MIDI para Windows, com piano roll, arranjo multipista e integração com teclados PSR-SX600.

![Plataforma](https://img.shields.io/badge/plataforma-Windows%20x64-0078D6?logo=windows)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)
![MIDI](https://img.shields.io/badge/formato-MIDI%20%7C%20STY-2878A5)

## 📖 Sobre o projeto

O **Rithm Lab** é um aplicativo desktop nativo para Windows que permite abrir, editar, reproduzir e criar arquivos de estilos Yamaha (`.sty`) e arquivos MIDI (`.mid` e `.midi`).

Com ele, é possível separar canais MIDI, editar notas individualmente, organizar seções do ritmo, ajustar timbres e parâmetros do mixer, gravar diretamente pelo teclado e reproduzir o resultado utilizando uma conexão USB-MIDI.

## 📚 Sumário

- [Visão geral](#viso-geral)
- [Interface e organização do arranjo](#interface-e-organizao-do-arranjo)
- [Gerenciamento de arquivos](#gerenciamento-de-arquivos)
- [Criação de novos ritmos](#criao-de-novos-ritmos)
- [Reprodução e transporte](#reproduo-e-transporte)
- [Player MIDI independente](#player-midi-independente)
- [Editor de piano roll](#editor-de-piano-roll)
- [Gravação MIDI pelo teclado](#gravao-midi-pelo-teclado)
- [Edição de timbres](#edio-de-timbres)
- [Mixer e automação MIDI](#mixer-e-automao-midi)
- [Reprodução pelo teclado USB](#reproduo-pelo-teclado-usb)
- [Integração com Yamaha PSR-SX600](#integrao-com-yamaha-psr-sx600)
- [Medidores de áudio](#medidores-de-udio)
- [Compatibilidade e preservação de dados](#compatibilidade-e-preservao-de-dados)
- [Build e instalação](#build-e-instalao)
- [Referências](#referncias)

Editor de estilos Yamaha e MIDI com piano roll, arranjo multipista e integração com teclados PSR-SX600.
O Rithm Lab é um aplicativo desktop nativo para Windows que permite abrir, editar, reproduzir e criar arquivos de estilos Yamaha (.sty) e arquivos MIDI (.mid e .midi).
Com ele, você pode separar canais MIDI, editar notas individualmente, organizar seções do ritmo, ajustar timbres e parâmetros do mixer, gravar diretamente pelo teclado e reproduzir o resultado utilizando uma conexão USB-MIDI.

## Visão geral

## Interface e organização do arranjo

## Gerenciamento de arquivos

## Criação de novos ritmos

## Reprodução e transporte

## Player MIDI independente

## Editor de piano roll

## Gravação MIDI pelo teclado

## Edição de timbres

## Mixer e automação MIDI

## Reprodução pelo teclado USB

## Integração com Yamaha PSR-SX600

## Medidores de áudio

## Compatibilidade e preservação de dados

## Build e instalação

## Referências

## Visão geral

O Rithm Lab oferece ferramentas para edição de estilos Yamaha e composição MIDI, incluindo:
Abertura e edição de arquivos .sty, .mid e .midi.
Separação e edição individual dos canais MIDI.
Navegação por seções de estilos Yamaha.
Piano roll detalhado com edição de notas.
Criação de ritmos do zero.
Gravação MIDI utilizando um teclado externo.
Edição de timbres General MIDI e parâmetros Yamaha.
Mixer com volume, pan, reverb e DSP.
Reprodução MIDI por USB.
Reconhecimento de acordes ACMP e transposição em tempo real utilizando regras Yamaha CASM Ctb2.

## Interface e organização do arranjo

### Seções do estilo

Ao abrir um arquivo de estilo, o Rithm Lab identifica os marcadores MIDI Yamaha e organiza o conteúdo nas seguintes seções:
Intro 1, Intro 2 e Intro 3.
Main A, Main B, Main C e Main D.
Fill A, Fill B, Fill C e Fill D.
- Break.
Ending 1, Ending 2 e Ending 3.
O reconhecimento dos marcadores considera os seguintes nomes:
| Seção | Marcadores reconhecidos |
| --- | --- |
| Intro | SInt, SInt2, SInt3 e Intro A, Intro B, Intro C |
| Ending | Ending A, Ending B, Ending C e Ending 1, Ending 2, Ending 3 |
| Break | Break, Fill In Break, Fill In BA e, como último alias, Fill In BB |

Quando marcadores específicos e genéricos coexistem, os nomes específicos têm precedência.
O Fill B continua associado ao marcador BB, mesmo quando esse marcador é utilizado como último alias para Break.
Marcadores de transição cruzada delimitam os trechos para impedir que as seções acumulem conteúdo de outras partes do arquivo. Cópias do mesmo marcador encontradas em outras faixas são ignoradas.
> ⚠️ **Importante: se o arquivo não possuir os marcadores de seção esperados, o Rithm Lab apresenta o conteúdo MIDI completo, sem criar divisões artificiais.**

- Clique em uma seção para selecioná-la sem iniciar a reprodução. Para tocar a seção selecionada, utilize o botão Reproduzir.
Durante a execução, uma linha vertical acompanha a posição atual da reprodução no piano roll.

### Faixas e canais MIDI

A tela de arranjo apresenta cada canal MIDI em uma faixa independente, contendo:
Nome e número do canal.
Botão S para Solo.
Botão M para Mute.
Mini piano roll.
Potenciômetros de VOL, PAN, REVERB e DSP.
Os potenciômetros podem ser ajustados arrastando o controle ou utilizando a roda do mouse.
Os canais Yamaha 9–16 recebem as seguintes identificações:
| Canal MIDI | Nome |
| --- | --- |
| 9 | Rhythm 1 |
| 10 | Rhythm 2 |
| 11 | Bass |
| 12 | Chord 1 |
| 13 | Chord 2 |
| 14 | Pad |
| 15 | Phrase 1 |
| 16 | Phrase 2 |

- Clique em uma faixa ou em sua miniatura para abrir o editor detalhado daquele canal.
Ao abrir uma seção, os canais 9–16 são apresentados inicialmente. Utilize + Canal no cabeçalho para adicionar qualquer outro canal MIDI de 1 a 16 que ainda não esteja exibido.

### Seleção de canais para reprodução

O seletor CANAIS, localizado na barra de reprodução, oferece duas opções:
- **Todos os canais:** reproduz todos os canais, respeitando os estados de Solo e Mute.
- **Canal do piano roll:** reproduz somente o canal aberto no editor detalhado.
O arranjo seleciona todos os canais por padrão. Ao abrir um piano roll, a seleção muda automaticamente para somente aquele canal.
Essa configuração pode ser alterada a qualquer momento, inclusive durante a reprodução.

## Gerenciamento de arquivos

Os comandos de arquivo ficam no menu padrão do Windows:
Arquivo
- Abrir
- Salvar
- Salvar como...
- Recentes
A lista de recentes mantém os cinco últimos arquivos abertos, armazenados no perfil local do usuário.
Para desfazer alterações de notas, utilize:
- Editar > Desfazer
Ctrl+Z
O histórico de desfazer também é utilizado por outras operações de edição descritas neste documento.

## Criação de novos ritmos

- Utilize Arquivo > Novo ritmo para criar um estilo vazio.
A configuração inicial inclui:
- Fórmula de compasso 4/4.
- Andamento de 120 BPM.
- Canais MIDI Yamaha 9–16.
- Nenhuma seção criada inicialmente.

### Referência CASM

Na primeira criação de um ritmo, o aplicativo pergunta se você deseja selecionar um arquivo .sty como referência CASM Ctb2.
Ao escolher um arquivo, o Rithm Lab armazena localmente somente os chunks CASM e os reutiliza automaticamente nos próximos ritmos.
Não são importados do arquivo de referência:
Notas MIDI.
Timbres.
Outros dados MIDI do estilo original.
Para gerenciar o modelo CASM, utilize:
- Arquivo > Definir referência CASM... para escolher ou substituir a referência.
- Remover referência CASM para apagar o modelo armazenado.
As regras CASM ficam associadas aos nomes das seções correspondentes. Se uma seção do novo ritmo não possuir uma regra compatível no modelo, ela não receberá essas regras.

### Adicionando e removendo seções

O novo documento começa sem seções.
- Utilize Adicionar, na lateral, para criar:
- Intro.
- Main.
- Fill.
- Break.
- Ending.
Cada seção pode ser criada com duração definida em compassos.
- Utilize Remover para excluir o marcador da seção ativa. O conteúdo MIDI existente é mantido.

### Fórmula de compasso

Acesse Editar > Compasso para escolher uma das fórmulas disponíveis:
2/4
3/4
4/4
6/8
9/8
12/8
A opção Personalizado permite configurar:
Numerador: de 1 a 32.
Denominador: 1, 2, 4, 8, 16 ou 32.
A fórmula também pode ser escolhida durante a criação de um novo ritmo.

### Ajustando a duração das seções

Na lista lateral, utilize:
-1 comp. para reduzir a duração da seção selecionada.
+1 comp. para aumentar sua duração.
As seções seguintes e seus eventos são deslocados conforme o ajuste.
Notas cortadas pelo novo limite podem ser removidas ou encurtadas.
Uma seção não pode ter menos de um compasso. A operação pode ser desfeita por Editar > Desfazer.

### Reorganizando as seções

- Utilize Reorganizar... na lateral para modificar a ordem das seções.
O conteúdo MIDI de cada bloco acompanha sua seção, incluindo notas distribuídas em diferentes faixas.
A operação pode ser desfeita com Editar > Desfazer.
A reorganização é recusada quando os limites das seções disponíveis não formam blocos contíguos seguros.

## Reprodução e transporte

A barra principal contém a área Reprodução, que reúne os controles de execução e gravação.

### Controles disponíveis

- **Reproduzir/Pausar:** inicia, pausa ou retoma a reprodução.
- **Gravar/Finalizar:** inicia, cancela a contagem ou encerra uma gravação MIDI.
- **Parar:** interrompe a execução.
- **Posição:** apresenta o tempo no formato compasso.tempo.tick.
- **Gravar em looping:** permite acumular passagens durante a gravação.
- **Som de tick:** ativa o clique de metrônomo.
A posição atual destaca o tempo conforme a fórmula de compasso MIDI.

### Reprodução e pausa

O botão Reproduzir muda para pausa durante a execução.
Ao clicar novamente, a reprodução continua do ponto em que foi suspensa.
Notas sustentadas são silenciadas durante a pausa e retomadas ao continuar.
A pausa não fica disponível durante a gravação.

### Som de tick

A opção Som de tick ativa um clique acentuado no primeiro tempo do compasso.
O clique funciona durante:
Reprodução.
Contagem regressiva para gravação.
Quando a saída MIDI não consegue reproduzir o clique, o aplicativo utiliza um som percussivo sintetizado em vez do beep padrão do Windows.

### Gravação pela barra principal

O botão vermelho Gravar/Finalizar, próximo ao player, controla o processo de gravação.
O destino da gravação é definido automaticamente conforme esta prioridade:
Canal ativo.
Último canal editado.
Primeiro canal com seção disponível.
Com Gravar em looping ativada, o aplicativo acumula as passagens da seção em loop.
A contagem de quatro tempos e o acompanhamento existentes são mantidos.

### Configuração de dispositivos

Configuração de áudio, ao lado do seletor CANAIS, abre as opções de seleção de:
Entrada de áudio.
Entrada MIDI.
Saída MIDI.
- Utilize Atualizar dispositivos para refazer a enumeração das portas disponíveis.

## Player MIDI independente

O Rithm Lab possui um player MIDI separado do editor principal.
Acesse:
MIDI > Abrir reprodutor MIDI...
Ele permite abrir arquivos .mid e .midi sem substituir o estilo que está sendo editado.
Dentro do player, o menu Arquivo oferece:
- Abrir MIDI... para trocar o arquivo na mesma janela.
- Recentes para acessar os últimos MIDI abertos.
A lista de recentes é compartilhada com o restante do aplicativo e permanece salva localmente.

### Configurações de reprodução

O player permite:
Selecionar as faixas desejadas.
Ajustar o BPM.
Ajustar a velocidade relativa entre 25% e 200%.
Reproduzir o arquivo uma vez.
Pausar e retomar a execução no tick atual.
Durante a reprodução, as faixas podem ser selecionadas ou desmarcadas. A alteração é aplicada no tick corrente, preservando a pausa quando ela estiver ativa.

### Visualização estilo Synthesia

A visualização utiliza um sistema semelhante ao Synthesia:
Notas das faixas selecionadas caem verticalmente em direção ao teclado.
O teclado visual possui 88 teclas.
As teclas acendem na cor correspondente à faixa ou canal durante cada nota.
As notas possuem contorno preto.
Com uma entrada MIDI selecionada na barra principal, as teclas físicas pressionadas também iluminam o teclado virtual.
- Clique e segure uma tecla para ouvi-la. Deslize entre teclas para tocar em glissando.
Ao soltar a tecla, a nota é encerrada e o sustain ou a cauda do timbre de audição é cortado, sem interromper a reprodução dos canais MIDI isolados.

### Timbres por faixa

No painel de faixas, selecione uma faixa e escolha um preset General MIDI.
A alteração de timbre vale para a próxima reprodução.
- Utilize Usar timbre do arquivo para restaurar o timbre original.
Faixas selecionadas que compartilham o mesmo canal MIDI precisam utilizar o mesmo timbre.

### Navegação e zoom

O player oferece:
Botões −/+ para ajustar o zoom vertical.
- Clique na barra de tempo para saltar diretamente a uma posição.
- Arraste na barra para buscar outra posição, inclusive durante a reprodução.
A reprodução utiliza a saída MIDI selecionada na janela principal.

## Editor de piano roll

O editor detalhado permite criar, modificar e organizar notas individualmente.

### Criar e editar notas

No piano roll:
- Clique com o botão esquerdo em uma área vazia para adicionar uma nota.
- Clique com o botão direito sobre uma nota para removê-la.
- Arraste o corpo da nota para mudar sua posição ou altura.
- Arraste a borda esquerda ou direita para ajustar a duração.
- Clique em qualquer tecla ou linha do piano roll para ouvir a nota pela saída MIDI selecionada.
Ao arrastar uma nota para outra altura, a audição acompanha a nova altura.
No teclado vertical, também é possível manter o botão esquerdo pressionado e arrastar pelas teclas para ouvir as notas sob o cursor. Ao soltar, a nota é encerrada.

### Seleção múltipla

Para selecionar várias notas, utilize:
Ctrl + clique.
Shift + clique.
Ao arrastar uma nota selecionada, todas as notas do grupo são movidas juntas.
- Pressione Delete para apagar:
As notas do trecho marcado na régua; ou
As notas selecionadas, quando não houver trecho marcado.

### Grade de edição

O campo Grade define a resolução utilizada para criação, movimentação e redimensionamento das notas.
As opções incluem:
1/4 a 1/128.
Tercinas de 1/8 a 1/32.
Livre (1 tick).
A duração inicial das notas acompanha a grade selecionada, respeitando o mínimo de uma semicolcheia.

### Velocity

O campo Velocity permite ajustar a intensidade MIDI das notas.
O intervalo disponível é de 1 a 127.
O comportamento depende da seleção:
Com notas selecionadas, altera a velocity de todas elas, inclusive em seleções múltiplas.
Sem notas selecionadas, define o valor padrão para as próximas notas criadas no canal aberto.

### Zoom

Os botões − e +, ao lado de Zoom, ampliam ou reduzem a visualização horizontal e vertical do piano roll.
O intervalo vai de 50% a 200%.
O enquadramento permanece centralizado sempre que possível, e o nível de zoom é compartilhado entre os canais.

### Quantização

O botão Quantizar permite alinhar os inícios das notas à grade escolhida.
A operação pode ser aplicada a:
Notas selecionadas.
Notas de um trecho marcado.
Todas as notas do canal.
A força da quantização pode ser ajustada entre 0% e 100%, permitindo correções parciais.
Também existe uma opção para ajustar a duração das notas, quantizando seus finais.

### Copiar e colar trechos

Para copiar notas de um intervalo:
- Arraste pela régua superior do piano roll para marcar o trecho.
- Clique em Copiar trecho ou pressione Ctrl+C.
- Clique em Colar ou pressione Ctrl+V.
- Clique no piano roll para escolher o ponto inicial da cópia.
As notas mantêm:
Altura.
Velocity.
Duração.
Posição relativa dentro do trecho.
As notas são alinhadas à grade escolhida. Aquelas que ultrapassarem o fim da seção são cortadas ou ignoradas.
Depois de coladas, as notas permanecem selecionadas em conjunto para facilitar o deslocamento.
Esc cancela a operação de colagem.
Ctrl+Z desfaz a operação.

### Duplicar notas entre seções e canais

A função Duplicar notas copia as notas do canal e da seção atuais para outra seção e canal.
São preservados:
Posição relativa.
Duração.
Velocity.
Notas que ultrapassarem o final da seção de destino são encurtadas. Notas com início fora dos limites da seção são ignoradas.
A operação pode ser desfeita com Ctrl+Z.

### Limites da seção

A rolagem horizontal do piano roll começa no início da seção selecionada, mantendo o compasso 1 à esquerda.
O fim da seção é identificado por uma linha vermelha no tick exato.
A área posterior fica sombreada para indicar que está fora do limite editável.
A numeração dos compassos reinicia em 1 no início de cada seção selecionada.

## Gravação MIDI pelo teclado

Com uma entrada MIDI aberta, selecione uma seção e utilize Gravar no editor detalhado.
O aplicativo inicia uma contagem regressiva de quatro tempos no BPM atual.
Depois da contagem:
A seção começa a ser reproduzida como acompanhamento.
O teclado externo pode ser utilizado para gravar novas notas.
As notas aparecem como prévia no piano roll durante a gravação.
Ao finalizar, as notas são inseridas no canal e na seção selecionados.

### Gravação com loop

- Ative Loop antes de iniciar a gravação para repetir a seção continuamente.
Nesse modo:
As passagens são acumuladas como takes sobrepostos.
Cada passagem concluída é reproduzida nas voltas seguintes como referência para a próxima gravação.
- Utilize Finalizar para encerrar o processo.
Sem Loop, a gravação termina automaticamente no final da seção.
Finalizar também encerra notas que ainda estejam pressionadas.
A contagem regressiva pode ser cancelada antes do início.
Cada gravação concluída representa uma única ação de desfazer, utilizando Ctrl+Z.
Durante a gravação, o botão Parar interrompe somente o acompanhamento, sem encerrar a captura MIDI.

## Edição de timbres

- Utilize Timbre... no editor detalhado para configurar o instrumento de cada canal na seção selecionada.
O editor permite definir:
Banco MSB.
Banco LSB.
Programa MIDI.

### Monitoramento pelo teclado

Enquanto o piano roll estiver aberto e houver entrada e saída MIDI selecionadas, o Rithm Lab pode direcionar a audição do teclado para o canal do piano roll.
Nesse modo:
O timbre selecionado é enviado ao canal do piano roll.
O Local Control do canal de entrada do teclado é temporariamente desativado.
As teclas físicas são ecoadas para o canal do editor.
Ao sair do piano roll, trocar a entrada ou saída MIDI ou fechar o aplicativo, as notas monitoradas são encerradas e o Local Control é restaurado.
Teclados que ignoram o comando MIDI Local Control (CC122) podem continuar reproduzindo a voz local além do timbre enviado pelo editor.
Sem uma entrada MIDI aberta, o aplicativo apenas envia o timbre ao canal do piano roll.
Se a seção não possuir um programa definido, o piano GM padrão é enviado.
O envio inicial é imediato e não modifica o arquivo MIDI.

### Capturar timbre do teclado

Com uma entrada MIDI conectada:
- Selecione o timbre desejado diretamente no teclado.
- Clique em Capturar do teclado.
Os valores recebidos são preenchidos automaticamente.
Também é possível pesquisar um dos 128 timbres General MIDI ou informar os valores diretamente, utilizando o Data List Yamaha.
- Clique em Aplicar para salvar as alterações no MIDI e enviar o timbre escolhido ao teclado.
A operação pode ser desfeita com Ctrl+Z.

## Mixer e automação MIDI

O Rithm Lab oferece controles de mixer por canal:
- **VOL:** volume.
- **PAN:** panorama estéreo.
- **REVERB:** intensidade de reverb.
- **DSP:** intensidade do efeito DSP.
Os controles são enviados ao teclado em tempo real e armazenados como controladores MIDI:
| Parâmetro | Controlador MIDI |
| --- | --- |
| Volume | CC7 |
| Pan | CC10 |
| Reverb | CC91 |
| DSP | CC94 |

Os valores são gravados no início da seção selecionada ou no início do arquivo completo, quando não há seção selecionada.
Eventos posteriores desses mesmos controladores são preservados como automação.

### Escalas dos controladores

O volume editado no aplicativo é enviado e gravado diretamente como CC7, na escala de 0 a 127.
Na entrada do SX600, o CC7 recebido é convertido da escala observada de 0–100 para a escala de painel 0–127.
Os valores CC7 que já existem no arquivo permanecem inalterados até serem editados.
Pan, Reverb e DSP utilizam a escala MIDI de 0–127.

### Valores padrão e automação

Os valores iniciais do mixer são:
| Parâmetro | Valor |
| --- | --- |
| Volume | 100 |
| Pan | 64 |
| Reverb | 40 |
| DSP | 0 |

Esses valores são apenas exibidos até que sejam ajustados.
Se houver mais de uma mensagem do mesmo controlador dentro de uma seção, o potenciômetro apresenta AUTO e fica bloqueado para evitar a sobrescrita da automação existente.

### Aplicar às seções compatíveis

A opção Aplicar às seções compatíveis propaga o ajuste para outras seções utilizadas pelo canal, desde que não possuam automação para aquele controlador.

### Mixer geral

- Marque Mixer geral, no cabeçalho do arranjo, para abrir os controles mestre de VOL, PAN, REVERB e DSP.
Cada ajuste é aplicado a todos os canais que não possuam automação para o controlador correspondente.
Os canais automatizados são preservados.

## Reprodução pelo teclado USB

O Rithm Lab pode reproduzir os arquivos MIDI utilizando o gerador de som de um teclado conectado por USB.

### Conexão com o PSR-SX600

- Conecte a porta USB TO HOST do SX600 ao computador.
- Abra o Rithm Lab.
- Selecione Digital Keyboard-1 na lista Saída MIDI.
Se necessário, teste também Digital Keyboard-2, que pode aparecer no Windows como uma segunda porta.
- Selecione uma seção e utilize Reproduzir para tocá-la em loop.
Se nenhuma seção estiver selecionada, o arquivo completo será repetido.
O botão Parar interrompe o loop e envia:
Note-off para as notas ativas.
Desativação do sustain.
Reset da saída MIDI.
BPM de reprodução
O campo BPM de reprodução começa com o andamento definido no arquivo.
É possível alterar o valor entre 30 e 300, inclusive durante a reprodução.
Esse ajuste afeta somente a execução pelo Rithm Lab e não modifica o andamento original armazenado no arquivo.

## Integração com Yamaha PSR-SX600

O Rithm Lab possui integração MIDI com o PSR-SX600, incluindo recebimento de acordes ACMP e utilização de regras Yamaha CASM Ctb2.

### Reconhecimento de acordes ACMP

Com a entrada MIDI do SX600 selecionada, o aplicativo recebe as mensagens SysEx Yamaha relacionadas ao ACMP.
O acorde reconhecido é apresentado no cartão Acorde ACMP.
O último acorde identificado permanece visível mesmo após o cancelamento do ACMP.

### Transposição em tempo real com CASM

Enquanto uma seção está sendo reproduzida, as notas dos canais que possuem regras Yamaha CASM Ctb2 são adaptadas ao acorde recebido.
Notas sem regras compatíveis permanecem inalteradas.
O processamento considera também blocos CASM que declaram várias seções no mesmo Sdec. Suas regras são reconhecidas para cada seção listada, inclusive Main B.
Para evitar notas fora do acorde, notas resultantes de NTT Melody que não pertençam ao acorde são aproximadas ao tom de acorde mais próximo.

### Mudança de acorde durante notas sustentadas

Quando o acorde muda:
As notas sustentadas são desligadas na altura anterior.
As mesmas notas são tocadas novamente na nova altura.
O note-off continua respeitando a duração original.
Ao receber o cancelamento do ACMP, o último acorde permanece ativo para a transposição.
Regras CASM de outros formatos ou que não sejam reconhecidas pelo aplicativo não são aplicadas.

### Timbres e Bank Select durante a reprodução

Ao iniciar uma seção isolada, o Rithm Lab reaplica em cada canal os valores mais recentes de:
Bank Select CC0.
Bank Select CC32.
Program Change.
São considerados os eventos encontrados antes do início da seção.
Mudanças de timbre que acontecem dentro da própria seção também são reproduzidas normalmente.

### Tratamento de SysEx

Os eventos SysEx armazenados no arquivo não são enviados ao teclado, evitando alterações inesperadas no instrumento.
A entrada SysEx utilizada para reconhecer os acordes ACMP é recebida separadamente.

### Sincronização do mixer com o teclado

Ao abrir um estilo, selecionar uma seção ou escolher uma saída MIDI, o aplicativo envia ao teclado os volumes correspondentes à seção ativa.
A sincronização inicial utiliza o estilo aberto como fonte, pois o SX600 não disponibiliza uma consulta MIDI padrão para recuperar todos os volumes atuais.
Depois dessa sincronização, mensagens recebidas de CC7, CC10, CC91 e CC94 atualizam os potenciômetros sem reenviar o controlador.
Para CC7 recebido, a conversão observada é de 0–100 para a escala do painel de 0–127.
Em controles automatizados, o valor convertido permanece visível com o indicador A, mas a automação e o arquivo são preservados.
O status apresenta:
CC bruto recebido.
Nível correspondente no mixer.
Confirmação do controlador enviado.
Valor.
Canal.
Saída MIDI selecionada.

### Limitações da reprodução USB

A reprodução envia a sequência MIDI diretamente ao gerador de som do teclado.
Ela não aciona o mecanismo interno de acompanhamento automático do SX600 e não faz o teclado carregar o arquivo .sty como um estilo.
A transposição CASM é aplicada às notas enviadas pelo Rithm Lab, utilizando os acordes ACMP recebidos.
Se as portas MIDI não aparecerem, confira o cabo USB e instale ou atualize o driver USB-MIDI Yamaha.

## Medidores de áudio

O Rithm Lab oferece medidores por faixa e um medidor de entrada de áudio estéreo.

### Medidor de atividade MIDI por faixa

Cada faixa do arranjo possui um medidor compacto que estima a atividade MIDI considerando:
Notas ativas.
Velocity.
Volume do canal.
Esse medidor representa uma estimativa de atividade MIDI, não uma medição do loudness acústico individual.

### Medidor ÁUDIO L/R

O medidor vertical ÁUDIO L/R captura o RMS dos canais esquerdo e direito da entrada de áudio selecionada em Configuração de áudio.
A opção Padrão do Windows utiliza a entrada padrão do sistema.
O medidor permanece à direita tanto do arranjo quanto do piano roll principal.
Quando não existe sinal de entrada, a atividade MIDI é utilizada como estimativa para os dois lados.

### Indicador de teclado MIDI

No canto inferior direito, o indicador Teclado MIDI conectado/desconectado informa o estado da conexão.
Ele fica verde somente quando a entrada ou saída MIDI selecionada e enumerada apresenta um nome reconhecido como Yamaha, SX600 ou Digital Keyboard.
Portas genéricas, como sintetizadores MIDI virtuais do Windows, não são identificadas como teclados conectados.
O aplicativo verifica os dispositivos ao abrir e depois a cada dois segundos.
Observação: a saída MIDI do teclado não retorna automaticamente o áudio ao computador. Para visualizar o som real nos medidores, conecte ou encaminhe a saída de áudio do teclado para uma entrada do PC.

## Compatibilidade e preservação de dados

O Rithm Lab aceita arquivos MIDI padrão com resolução PPQN dentro de arquivos .sty.
Durante o salvamento, preserva os chunks adicionais reconhecidos, incluindo:
- `CASM`
- `OTSc`
Metadados.
Marcadores.
Comandos MIDI.
Eventos SysEx.
A transposição em tempo real reconhece regras Yamaha CASM Ctb2.
Arquivos com ordem de chunks, contêineres ou variantes não suportados podem ser recusados ou reproduzidos sem a aplicação das regras que não puderem ser interpretadas.
O Rithm Lab não converte automaticamente um MIDI comum em um estilo Yamaha válido.

### Marcador SFF2

Os ritmos criados pelo aplicativo incluem o marcador SFF2, necessário para identificar o arquivo como estilo Yamaha.
Arquivos .sty exportados antes dessa correção precisam ser recriados ou salvos novamente utilizando esta versão.
O teclado não deve carregar o arquivo antigo como um estilo válido.

### Uso com arquivos do PSR-SX600

O programa permite abrir estilos armazenados em pastas do computador ou em pendrives.
Para copiar um ritmo do SX600:
- Utilize as funções do teclado para salvar o ritmo em um dispositivo USB compatível.
- Conecte o pendrive ao computador.
- Abra o arquivo .sty no Rithm Lab.
Faça as alterações desejadas.
- Utilize Salvar como... para criar uma cópia segura.
Transfira a cópia para o pendrive.
Carregue o arquivo no teclado conforme as instruções do manual.
> ⚠️ **Limitações importantes:**

O editor não acessa diretamente a memória interna do teclado.
Ritmos de fábrica não são modificados.
A compatibilidade depende da estrutura específica do arquivo.

## Build e instalação

### Requisitos

Windows x64.
.NET 8.
Inno Setup 6 para gerar o instalador.

### Compilação

O executável de desenvolvimento é gerado em:
bin\Release\net8.0-windows\RithmLab.exe
Para compilar o projeto em modo Release:
```powershell
dotnet build RithmLab.csproj -c Release
```

### Autotestes

Para executar os testes internos:
```powershell
.\bin\Release\net8.0-windows\RithmLab.exe --self-test
Para executar os testes do player MIDI:
powershell
.\bin\Release\net8.0-windows\RithmLab.exe --midi-player-self-test
```

### Gerar o instalador

O instalador utiliza Inno Setup 6 e publica um aplicativo autocontido para Windows x64.
Antes de executar a publicação, coloque o arquivo de ícone em:
assets\RithmLab.ico
O mesmo ícone será incorporado ao executável e utilizado pelo instalador e pelos atalhos.
Execute:
```powershell
.\installer\build-installer.ps1
O instalador será gerado em:
dist\installer\RithmLab-Setup-1.0.0-x64.exe
```

### Características da instalação

Instalação por usuário.
Não exige privilégios de administrador.
Cria atalho no menu Iniciar.
Oferece atalho opcional na área de trabalho.
Verifica a presença do ícone e do compilador Inno Setup antes da publicação.

## Referências

As seguintes fontes foram utilizadas como referência para o desenvolvimento e a compreensão dos recursos relacionados a estilos Yamaha e edição MIDI.
- Yamaha PSR-SX600 — produto e especificações — informações sobre estilos integrados, memória para expansão e integração com Yamaha Expansion Manager.
- One Man Band — editor de estilos e MIDI — referência de funcionalidades, incluindo editor de estilos, piano roll e visualização de eventos.
- Downloads Yamaha — portal oficial de manuais, softwares e downloads. Selecione sua região para localizar o manual do PSR-SX600.

### Créditos e independência do projeto

Rithm Lab é um projeto independente, sem afiliação oficial com a Yamaha ou com o software One Man Band.
Yamaha, PSR-SX600 e demais marcas mencionadas pertencem aos seus respectivos proprietários.

---

## 📄 Licença

Este repositório não especifica uma licença de distribuição neste documento. Consulte o arquivo de licença do projeto, caso exista.

**Rithm Lab** é um projeto independente, sem afiliação oficial com a Yamaha ou com o software One Man Band. Yamaha, PSR-SX600 e demais marcas mencionadas pertencem aos seus respectivos proprietários.
