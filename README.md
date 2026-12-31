# PowerMonitor

Programa de Windows (.NET 10, WPF) que **mede** (com tomada inteligente) ou **estima** (por software) o consumo de energia do PC e de outros aparelhos, guarda o histórico em um banco local (SQLite) e mostra consumo, custo em reais com os impostos da conta de luz, projeção do mês, calendário de consumo e simulação da conta por bandeira tarifária.

🌐 **Site do programa:** https://itsnotnilo.github.io/PowerMonitor/ — apresentação, como funciona e download da versão mais recente.

## Requisitos
- Windows 10 ou 11 (64 bits).
- **.NET 10 SDK** (https://dotnet.microsoft.com/download/dotnet/10.0): o `instalar.cmd` e o `testar-tudo.cmd` compilam o projeto.
- Para mexer no código, abra **`PowerMonitor.sln`** no Visual Studio (ou rode `dotnet build PowerMonitor.sln -c Release`): ela reúne os 6 projetos e os documentos.
- **`analisar-codigo.cmd`** procura código sem uso (usings, membros privados, atribuições e parâmetros) e grava `analise-resultado.txt`. Só lê: não altera nenhum arquivo. Compila em Debug com os analisadores ligados (`Directory.Build.props` e `analise\codigo.globalconfig`, que só agem nessa chamada).
- Terminal aberto **como administrador** (instalar, testar e ler os sensores do PC).

## Instalar e atualizar

    instalar.cmd      (terminal como administrador)

Publica o painel em `C:\PowerMonitor`, cria atalhos na Área de Trabalho e no Menu Iniciar e abre o programa.
Para atualizar: feche o programa (ícone da bandeja > **Sair**), extraia a versão nova por cima da pasta do projeto e rode `instalar.cmd` de novo.
O banco e as configurações ficam em `%LOCALAPPDATA%\PowerMonitor` e não são tocados.

`limpar-sobras.cmd` apaga, uma vez só, arquivos antigos que sobraram de versões anteriores (pede confirmação). Não mexe em banco, configurações nem relatórios.

## Instalar em outros PCs (instalador)

O `instalar.cmd` serve para o PC onde você mexe no código (precisa do .NET 10 SDK). Para instalar em **outro PC, sem .NET nem SDK**, gere o instalador:

1. Instale o **Inno Setup 6.3 ou mais novo** (gratuito: https://jrsoftware.org/isinfo.php) no PC onde você compila.
2. Rode **`gerar-instalador.cmd`** (não precisa de administrador). Ele publica o programa **com o .NET junto** e gera `installer\saida\PowerMonitor-Setup.exe` e o `PowerMonitor-Setup.exe.sha256` de conferência (desde a 13.26, os dois vão juntos na release: o atualizador do programa exige o `.sha256` e confere o instalador baixado antes de executar). O texto da tela também fica em `gerar-instalador-log.txt`.
3. Copie o `PowerMonitor-Setup.exe` para o outro PC e rode como administrador. Ele instala em `C:\PowerMonitor` (a mesma pasta do `instalar.cmd`, então atualiza no lugar), cria os atalhos e oferece abrir o programa. Junto vai o **guia de primeiro uso** (`Tutorial-Primeiro-Uso.md`, na pasta do programa, sem atalho no menu Iniciar) — ele ensina a medir, configurar a tarifa e o ciclo na primeira vez.

- **Atualizar:** rode o instalador novo por cima. Se o programa estiver aberto, ele pergunta e fecha; o banco e as configurações (`%LOCALAPPDATA%\PowerMonitor`) não são tocados.
- **Desinstalar:** pelo "Aplicativos instalados" do Windows. Remove os arquivos e a tarefa "Iniciar com o Windows"; pergunta se quer apagar também o histórico (a resposta padrão é **Não**).
- O instalador não é assinado digitalmente: o Windows (SmartScreen) e alguns antivírus podem avisar na primeira vez.

## O painel

Janela principal:
- **Agora** (watts), **Esta hora**, **Hoje** e **Ciclo** da conta (kWh e R$), projeção do período e gráfico de consumo por hora de hoje.
- **Barra de fontes** no topo, centralizada: *Geral* (soma de tudo), *Estimado* (só o PC estimado) e *Medido* (soma das tomadas). O *Estimado* aparece enquanto o PC está sendo estimado; o *Medido*, quando há tomada visível. Em janela estreita a barra desce para uma segunda linha.
- **Selo** ao lado da engrenagem: *Estimado* (laranja), *Medido* (verde) ou *Híbrido* (roxo: no Geral de um dia em que o PC é estimado e outras tomadas medem outros aparelhos, ou quando o PC é medido e o monitor estimado está ativo). O cartão do ciclo acompanha a cor do selo.
- **Tour guiado:** na primeira abertura, depois da janela de boas-vindas, o painel mostra um tour que destaca cada parte (Agora, Hoje/Mês, bandeiras, Histórico, tomadas, monitor e engrenagem) com uma explicação curta; dá para ver de novo no botão **Ver o tour de novo** do painel da engrenagem. O passo do monitor pergunta como medir o monitor (na tomada, com os watts informados, ou sem medir).
- **Diagnóstico do computador** (botão no painel da engrenagem): lista o que este computador informa ao programa (tipo de chassi, potência da CPU e da placa de vídeo, bateria, brilho, sensores da placa-mãe), com o estado de cada leitura e o valor de agora, e copia o relatório. Só lê; atualiza a cada 3 s.
- **Linha de tomadas** (quando há tomadas cadastradas; aparece no Geral, como atalho, e no Medido; some no Estimado): botão *Todas* (com 2 ou mais tomadas visíveis) e um botão por tomada, com o nome que você deu.
  - *Bolinha:* verde = a tomada está respondendo; cinza = sem resposta.
  - *Alfinete:* as fixadas vêm primeiro (alfinete verde). Ao passar o mouse num botão não fixado aparece o alfinete cinza; clicar nele fixa.
  - *Clique* abre a tomada; *duplo clique* abre o painel dela (nome e alfinete, salvos sozinhos); *botão direito* abre o menu: *Renomear* (no próprio botão: Enter salva, Esc cancela), *Configurações*, *Fixar/Desafixar* e *Ocultar*.
  - *Muitas tomadas:* o que não cabe vai para o botão **+N**, que abre uma lista com busca (sem diferenciar maiúsculas e acentos), com as fixadas no topo. *Ocultar* tira a tomada da linha sem apagar nada: ela continua medindo e somando no Geral, e aparece no fim da lista (ou no botão *Ocultas*) com a opção **Mostrar**.
  - IP, senha e função da tomada continuam no botão **Tomadas**.
- **Dia híbrido** (Geral): o cartão *Agora* ganha uma barra verde/laranja com os watts das tomadas e do PC estimado; *Hoje* ganha uma linha fininha com a parte medida e a estimada do dia; o aviso do topo diz que só o PC é estimado.
- Botão **Impostos** e seção **Configurações** (tarifa, ICMS, PIS/COFINS, datas de leitura, fonte do PC). Os ícones da bandeira ficam na seção **Histórico**. Interruptor lua/sol para o tema escuro ou claro.
- Na primeira abertura, a janela **Boas-vindas** guia os 4 passos do primeiro uso (como medir, Desktop ou Notebook, tarifa e ciclo de leitura); depois, reabra em **Primeiros passos** no painel da engrenagem.

**Histórico** (calendário): *Mês*, *Ciclo* da conta e *Ano*. Cada dia mostra kWh e R$ e bolinhas de origem:
laranja = estimado pelo programa, verde = medido pela tomada, **azul = recuperado da tomada** (veja abaixo), vazia = sem medição.
O tom do dia indica a intensidade e os ciclos da conta aparecem sombreados. Clique em um dia para ver o consumo **hora a hora**.
A dica do nome do mês mostra quando os dados foram atualizados e quanto foi recuperado da tomada.

Janela larga (1320 px ou mais) mostra cartões extras:
- **Consumo por dia**: últimos 30 dias, mês ou 12 meses (cores por origem ou por intensidade) e o modo **Perfil por hora**, com o consumo médio de cada hora do dia nos 30 dias anteriores e o de hoje por cima.
- **Comparação com o período anterior**: mês atual contra o mês passado e ciclo atual contra o anterior.
- **Simulação da conta por bandeira**: quanto a conta fica em cada bandeira (verde, amarela, vermelha).
- **Consumo por fonte**: rosca do PC e de cada outro aparelho (Hoje, Mês ou Ciclo). Só aparece com 2 ou mais fontes.

**Bandeja do sistema:** fechar a janela (X) esconde o painel e a medição continua. Menu do ícone: *Abrir painel*, *Mostrar widget*, *Iniciar com o Windows* e *Sair*. O ícone ganha contorno da cor da bandeira ativa (opção de piscar).
**Iniciar com o Windows** cria a tarefa "PowerMonitor" no Agendador de Tarefas (elevada, sem limite de 72 h). Ative abrindo o `PowerMonitor.exe` direto (não por `dotnet run`) e deixe a pasta em lugar fixo, como `C:\PowerMonitor`.
Só uma cópia roda por vez. Para remover a tarefa na mão: `schtasks /Delete /TN PowerMonitor /F`.

**Widget:** mini janela com watts, custo por hora e custo de hoje. Por padrão fica atrás das outras janelas (área de trabalho); no menu do botão direito há *Ficar sempre à frente das janelas*.

## Tomadas inteligentes

Botão **Tomadas**: cadastre quantas quiser e dê um nome a cada uma. Tipos:
- **TP-Link Tapo (P110/P115):** informe o IP da tomada e o e-mail e a senha da conta TP-Link. Leitura direta pela rede local (biblioteca KasaTapoClient), testada na P110 com firmware 1.4.3.
- **Shelly** (Gen1 a Gen4) e **Tasmota:** leitura direta pela rede local, sem nuvem. Use *Detectar na rede*.
- **Home Assistant:** lê o sensor de potência de qualquer tomada que já esteja nele. Informe o endereço (http://IP:8123), um token de acesso de longa duração e a entidade do sensor em W.

**Função da tomada** (campo na janela da tomada):
- **Mede o PC** (padrão): o consumo dela é o do computador, e o programa deixa de estimar o PC.
- **Outro aparelho** (monitor, roteador, geladeira...): o consumo soma ao do PC, sem contar em dobro.

Como o total é calculado: se alguma tomada "Mede o PC" responde, o PC é medido e o total soma essas tomadas com as dos outros aparelhos. Se nenhuma tomada do PC responde (não existe ou caiu), o PC é **estimado** e o total soma a estimativa com os outros aparelhos medidos. Uma tomada que fica sem resposta aparece com a bolinha cinza no botão dela; o programa tenta de novo sozinho. Estimado e medido ficam sempre em registros separados. A função vale a de hoje para todo o histórico: trocar a função reclassifica a tomada na rosca "Consumo por fonte", sem mudar os totais.

**Monitor estimado:** com uma só tomada medindo o PC, o programa pergunta o que fazer com o monitor — está na tomada (já medido), informar o consumo em watts (estimado, com valor fixo) ou não medir. O botão **Monitor estimado** na engrenagem reabre essa escolha. Na tela, um aviso explica onde ver o consumo (etiqueta atrás do monitor, manual ou página de especificações) e que a etiqueta costuma trazer só o máximo: cadastre sempre o valor típico, em operação — por exemplo, no Dell SE2726HG a etiqueta diz 40 W, mas o típico é 19,7 W. O monitor estimado aparece na linha própria "Monitor (estimado)" do painel e o selo vira "Híbrido" quando parte do total é estimada.

**Passo do monitor no tour guiado (13.11):** o tour agora tem um passo só para o monitor, com as mesmas 3 opções para selecionar dentro do próprio cartão do tour — ele aparece mesmo sem nenhuma tomada, que é o caso de quem mede o PC por estimativa. A escolha salva na hora e o painel reflete na hora (linha "Monitor (estimado)", selo "Híbrido"); reabrir o tour mostra a opção marcada e permite trocar.

**Importação da conta em PDF — lote 1 (13.9):** além de EDP São Paulo, Cemig, Light e Enel, o programa agora lê as contas da Neoenergia Coelba, Neoenergia Pernambuco (mesmo modelo da Coelba), Copel, CPFL Paulista e Celesc — 9 distribuidoras no total, com detecção pelo CNPJ da conta. Na Celesc o ICMS tem duas faixas e o consumo vem dividido em duas linhas, que o programa soma; em ciclo misto, a bandeira do fim do ciclo fica para confirmar na tela de conferência quando a conta não diz qual era (Celesc e Neoenergia sem a frase da bandeira). Os rótulos da Light, da Copel, da CPFL Paulista e da Celesc ainda são provisórios até validar com uma conta real.

**Importação da conta em PDF — lote 2 (13.10):** mais 5 distribuidoras — RGE (parser próprio, DANF3E Série 0), Neoenergia Elektro (mesmo modelo da Coelba) e Equatorial Pará, Maranhão e Goiás (um só parser) — 14 distribuidoras no total. A Equatorial imprime TE+TUSD numa tarifa só, sem separar: o programa guarda a tarifa única combinada e a tela de conferência avisa isso. A bandeira da Neoenergia agora usa a frase "Na data da leitura a bandeira em vigor é a <COR>" da conta como regra preferencial — com ela, o ciclo misto já vem com a bandeira do fim do ciclo. Os rótulos da RGE e das três Equatorial ainda são provisórios até validar com uma conta real.

**Importação da conta em PDF — lotes 3 a 8 (13.12):** as 26 distribuidoras restantes de uma vez — CPFL Piratininga, EDP Espírito Santo, Neoenergia Cosern e Brasília, Equatorial Piauí, Alagoas e Amapá, CPFL Santa Cruz, Âmbar Amazonas e Roraima, Sulgipe, ELFSM, Cocel, Eletrocar, Hidropan, Muxenergia, Nova Palma Energia e as 9 Energisa (Mato Grosso, Paraíba, Mato Grosso do Sul, Sergipe, Sul-Sudeste, Tocantins, Rondônia, Minas Rio e Acre) — 40 distribuidoras no total. O seletor da tela de conferência oferece as 40. A Âmbar imprime a tarifa com a bandeira embutida: o programa recupera a tarifa base por (soma do Consumo − soma do Adicional) ÷ soma dos kWh, e o ICMS dela (mascarado como `*` na conta) fica para preencher na revisão. A CEA (Amapá) tem ainda o layout antigo (Série U, 2022) como fallback: se a conta não for o modelo Equatorial, o programa lê a Série U (TUSD e TE separados). Ficaram de fora 4 distribuidoras, cada uma por falta de uma conta real para confirmar o layout: CEEE, DME, Chesp e Demei. Os rótulos de cada modelo novo ainda são provisórios até validar com uma conta real.

**Revisão das tabelas de CPU (13.13):** todos os 149 Intel notebook conferidos um a um no ARK e todos os 737 AMD conferidos nas especificações oficiais — 29 TDPs corrigidos (1 Intel: i5-1135G7 de 28 W para 15 W, os 28 W são o cTDP-up; 28 AMD, entre eles A10-7700K de 55 W para 95 W, A10-6790B/6800B e A8-6600K para 100 W, Phenom II X4 965 de 80 W para 125 W, e as APUs móveis Kaveri que estavam com 100 W — A8-7200P 35 W, A8 PRO-7150B 19 W, A6 PRO-7050B 17 W) e 43 modelos AMD adicionados (o refresh Ryzen 8000 de dezembro/2026, as variantes H dos Ryzen 7000 e dos Ryzen AI 400, e os Athlon desktop antigos). Ficaram com o valor da tabela por falta de TDP oficial único 7 modelos: o Phenom II N960 (o modelo não existe — provável erro de nome) e os 6 Ryzen Z (handheld; a AMD só publica a faixa de cTDP). **Corrigido da 13.13:** as 67 chaves AMD com prefixo "6th Gen"/"7th Gen" foram renomeadas sem o prefixo, porque o Windows não reporta a geração no nome da CPU e elas não resolviam — agora resolvem a partir do nome real do Windows. No mesmo Corrigido, mais 4 chaves Phenom II renomeadas pelo mesmo motivo (P650/P860 ganharam o "Phenom II"; 1075T/965 ganharam o "X6"/"X4"). **13.14:** os CPUs AMD anteriores ao Zen saíram da tabela (A-Series, PRO A-Series, Phenom, FX, E-Series, Sempron e Athlon pré-Zen — 217 chaves; a tabela AMD ficou com 563 chaves, só Zen em diante). Numa máquina pré-Zen o programa segue funcionando, com o TDP padrão de 65 W no lugar do TDP da CPU. **Corrigido da 13.14:** no modo Notebook o programa não pergunta mais sobre o monitor — nem o passo "O monitor" do tour (5 passos em vez de 6) nem a pergunta ao cadastrar uma tomada medindo o PC — porque a tela embutida já entra na estimativa; o botão "Monitor estimado" da engrenagem continua abrindo a pergunta para quem usa monitor externo. **13.15:** botão "Comprar tomada" na janela de tomadas: mostra 3 tomadas com medição de energia (Tapo P110 R$ 69,00, Ekaza a partir de R$ 56,99, kit 3 Tuya a partir de R$ 36,85) e abre o link de afiliado da Shopee no navegador. +9 checks no autoteste do painel; esperado 929 verificações no Desktop e 921 no Notebook. **Corrigido da 13.15:** as 3 opções mostram só o nome, sem preço, porque o preço varia. **Corrigido2 da 13.15:** a dica ao lado do botão "Comprar tomada" agora diz "Indicação de tomadas compatíveis com o sistema". **Corrigido3 da 13.15:** o selo do widget agora mostra o tipo da medição (Medido, Híbrido ou Estimado) com as mesmas cores do selo do painel. +4 checks no autoteste do painel; esperado 933 verificações no Desktop e 925 no Notebook. **13.16:** atualizador automático: o programa verifica sozinho se há versão nova no GitHub Releases (no máximo 1 vez por dia, em segundo plano) e tem o botão "Verificar atualizações" em Configurações; se houver versão nova, baixa o Setup.exe e roda o instalador por cima, mantendo o histórico. O repositório no GitHub ainda não existe — as constantes GitHubOwner/GitHubRepo em UpdateChecker.cs precisam ser preenchidas antes de publicar. +10 checks no autoteste do painel; esperado 943 verificações no Desktop e 935 no Notebook. **13.26:** segurança (auditoria de 30/12/2026): a Tapo só aceita IP privado da rede de casa na porta padrão e o protocolo antigo (securePassthrough) só entra com a opção **Permitir protocolo antigo** ligada na tomada — sem ela, a senha não é enviada; o atualizador só aceita o asset `PowerMonitor-Setup.exe` de host do GitHub e só executa com o `PowerMonitor-Setup.exe.sha256` da release conferindo; CSV exportado neutraliza nome começando com `= + - @`. +14 checks (+6 CLI, +8 painel); esperado 1065 verificações no Desktop e 1056 no Notebook. **13.27:** segurança do PDF da conta (auditoria de 31/12/2026): o leitor de PDF agora usa o pacote oficial `PdfPig` (antes era um pacote de mesmo nome de outro dono, sem procedência confirmada) na versão com a correção da recursão sem limite, e a importação ganhou tetos — arquivo até 20 MB conferido durante a leitura, no máximo 50 páginas, 20 mil palavras por página e 400 mil caracteres extraídos. +2 checks; esperado 1067 verificações no Desktop e 1058 no Notebook.

Uma tomada removida some da linha de tomadas, mas o que ela gravou continua somado no Geral.

### Histórico guardado na tomada (Tapo)
A Tapo guarda na memória dela os últimos 7 dias hora a hora e os totais diários dos últimos 3 meses. Ao cadastrar uma tomada Tapo — ou na primeira vez em que uma tomada já cadastrada responde depois de atualizar — o PowerMonitor primeiro só detecta o que falta no banco e pergunta uma única vez se você quer restaurar, mostrando o período e o total encontrados. Nada é gravado antes do sim. Se você recusar, a opção continua em *Tomadas > [nome da tomada] > Restaurar histórico* e o programa não pergunta de novo nem importa escondido. Quem aceitou entra nas recuperações automáticas seguintes (pouco depois de abrir o programa e depois a cada 3 horas).
Regras: só horas e dias já encerrados; os últimos 7 dias vêm hora a hora e os dias anteriores pelo total diário, sem inventar detalhe por hora; compara com o que já existe e grava só a diferença (rodar de novo não duplica nem apaga nada); tomada que mede o PC desconta a estimativa do PC no mesmo período; diferenças de ruído são ignoradas; se um trimestre do histórico diário falhar, o restante pode entrar e o programa avisa que a restauração foi parcial. Esses registros ficam marcados como recuperados (bolinha e barras azuis, e a dica do mês).

**Diagnóstico do histórico:** em *Tomadas*, selecione uma tomada Tapo e clique em **Diagnóstico do histórico** para ver o que ela devolve (contadores, horas, dias e meses). Só leitura. Também por linha de comando: `--tapo-history`.

## Estimativa por software (sem tomada)
Enquanto não há tomada do PC respondendo, o programa estima: tomada = (CPU + GPU + resto) / eficiência da fonte, com o TDP da CPU vindo da tabela interna (`data\cpus_*.json`), sensores de CPU/GPU e uma curva de eficiência do 80 PLUS (configurável em Configurações). A tabela Intel tem 677 modelos, incluindo a 1ª geração (i3/i5/i7 de 2008–2010, na grafia que o Windows escreve — ex.: “i7 CPU M 620” = 35 W); esses apelidos ficam em `data\cpus_extras.json`, para não se perderem quando o JSON é regenerado a partir do CSV. Um aviso no topo lembra que o valor é estimado. As constantes do "resto" ficam em `src\PowerMonitor.Core\Estimation\EstimationConfig.cs`.

## Modo Notebook (Fase 3, Etapa B)
Em **Configurações**, o seletor **Tipo de computador** tem *Automático* (padrão: sugere pelo diagnóstico — chassi e bateria), *Desktop* e *Notebook*. No modo Notebook saem *Potência da fonte*, *Certificação* e *Eficiência fixa* e entram *Potência do carregador* (opcional, só informação), *Eficiência do carregador* (~85%), *Tamanho da tela*, *Estimar a tela pelo brilho* e *Não contar consumo na bateria*. Trocar o modo vale na hora, sem reiniciar o programa.

O cálculo do notebook é: tela = potência máxima da tela (13,3" = 6 W; 14" = 7 W; 15,6" = 9 W; 17,3" = 12 W a 100% de brilho) × (0,35 + 0,65 × brilho%); consumo interno = CPU + GPU + resto + tela; **na tomada**, parede = (interno + carga da bateria) / eficiência do carregador; **na bateria**, a parede é 0 para a conta (o consumo interno continua no painel, com a linha *"Na bateria: … W internos — não entra na conta de luz"*). Os intervalos na bateria são gravados com uma marca própria e ficam fora do kWh e do custo do dia, do mês e do ciclo. Sem brilho ou sem taxa de carga/descarga, a leitura fica parcial (o painel avisa); na bateria, se o consumo estimado divergir da taxa de descarga medida além de 5 W ou 25%, a leitura também fica parcial — é o sinal de que a estimativa (CPU por uso × TDP, tela ou resto) não fecha com a medida, e a calibração da Etapa C trata disso.

Pela linha de comando: `--set modo auto|desktop|notebook`, `--set carregador 85`, `--set carregador-w 65`, `--set tela 15,6`, `--set tela-brilho on|off`, `--set bateria fora|conta`. Autoteste sem hardware: `PowerMonitor.Cli.exe --selftest-notebook`.

**Calibração pela bateria (Fase 3, Etapa C):** na bateria, a taxa de descarga é a verdade de campo — `resto real = descarga − CPU − GPU − tela`. O programa coleta só amostras válidas (CPU e GPU lidas do sensor, brilho informado, descarga estável em ±10% por 60 s ou mais, resto real positivo; o resto é descartado) e, com 20 amostras ou mais, a mediana delas vira o resto calibrado, limitado a ±50% do resto estimado — nunca no Desktop, só no Notebook. O valor e a contagem de amostras ficam guardados e sobrevivem a reiniciar o programa; o diagnóstico mostra a linha *"Calibração: resto estimado X W → calibrado Y W (N amostras)"* (ou *"sem calibração ainda"* enquanto coleta). Para recomeçar do zero, use o botão **Redefinir calibração** nas configurações (só aparece no modo Notebook). A tela não é calibrada aqui: se a tabela da tela mudar um dia, redefina a calibração. Autoteste sem hardware: `PowerMonitor.Cli.exe --selftest-calibration`.

**Proteção contra travamento dos sensores:** na primeira abertura, cada grupo de sensores (CPU, placa de vídeo, placa-mãe) é testado em um processo separado. O que travar fica desativado e o programa usa o WMI do Windows no lugar. O resultado fica em `%LOCALAPPDATA%\PowerMonitor\hw-probe.json` e só é refeito quando mudam hardware, driver, Windows ou biblioteca. Para refazer: `dotnet run --project src\PowerMonitor.Cli -c Release -- --hw-probe --force`.

## Conta de luz e bandeiras
Valores da conta (itens TUSD e TE sem tributos, e as alíquotas da própria conta), em **Impostos** ou pela linha de comando. Os tributos entram "por dentro": valor final = (tarifa + bandeira) / [(1 - ICMS) x (1 - PIS/COFINS)]. Com 0,7867, ICMS 18% e PIS/COFINS 5,95% dá R$ 1,0201 por kWh. Cada registro grava a tarifa vigente na hora, então mudar o valor depois não altera o passado.

Dá para importar a conta em PDF: em **Impostos** (ou no passo 3 das **Boas-vindas**), o botão **Importar da conta (PDF)** lê a conta das 40 distribuidoras suportadas (EDP SP e ES, Cemig, Light, Enel, Neoenergia Coelba/PE/Elektro/Cosern/Brasília, Equatorial PA/MA/GO/PI/AL/AP, Energisa MT/PB/MS/SE/Sul-Sudeste/TO/RO/Minas Rio/AC, Âmbar AM/RR, CPFL Paulista/Piratininga/Santa Cruz, RGE, Copel, Celesc, Sulgipe, ELFSM, Cocel, Eletrocar, Hidropan, Muxenergia e Nova Palma), mostra os valores na tela de conferência para corrigir e só salva ao confirmar — o arquivo PDF não é guardado nem sai do computador. Equatorial, Energisa, Sulgipe e Cocel trazem a tarifa como um valor único combinado (TE+TUSD somados), que o programa guarda como está e mostra na revisão. Quando o ciclo fecha e a conta nova ainda não foi importada, o painel mostra um aviso discreto pedindo a conta nova (dá para dispensar até o próximo ciclo). Na Cemig a tarifa vem como valor único (a conta não separa TUSD e TE no residencial) e as leituras vêm sem ano (o ano é inferido pelo mês de referência). Os rótulos da Light ainda são provisórios: se a conta dela não for reconhecida, a tela de conferência deixa os campos para preencher.

**Ciclo do mês:** com as datas de leitura (atual e próxima prevista), o período vai do dia seguinte à leitura anterior até a próxima leitura. Passada a data, avança sozinho com 30 dias estimados até você informar as novas datas — e as telas de configuração já mostram as datas avançadas (a leitura vencida vira a atual e a próxima aparece como estimativa). Sem datas, vale `--set cycle 12 11` (dias fixos do mês).

**Bandeiras** (na seção Histórico, três ícones): um clique ativa a bandeira do mês; na amarela, duplo clique define o valor; na vermelha, o clique escolhe o patamar I ou II e o duplo clique define os valores. Valores de referência (ANEEL, sem tributos): amarela 0,01885; vermelha I 0,04463; vermelha II 0,07877 por kWh. Se o kWh foi informado como "valor final", a bandeira é ignorada.

## Linha de comando
Rode com `dotnet run --project src\PowerMonitor.Cli -- <comando>` (ou use o executável publicado).

    --cpu "nome da CPU"            TDP da CPU na tabela
    --json                         varredura do hardware em JSON (sem argumento: varredura em texto)
    --watch [1 a 5] [--eff 80]     watts ao vivo, a cada n segundos
    --collect --save 10            coleta e grava no banco (--duration s, --db caminho)
    --history [n]                  últimos registros e kWh de hoje
    --report                       consumo e custo do período
    --config                       configurações atuais
    --dbstats                      resumo do banco (registros por série)
    --hw-probe [--force]           sensores ativos neste PC
    --detect-plugs / --plug-read   procurar tomadas na rede / ler as cadastradas
    --tapo-history ["nome"]        diagnóstico do histórico de uma tomada Tapo (só leitura)
    --set tariff|flag|icms|piscofins|rate|eff|cycle|reading|psu|bandeira|bandeira-valor ...
    --set modo|carregador|carregador-w|tela|tela-brilho|bateria   modo Notebook (Etapa B)
    --set plug-add "Nome" shelly|tasmota|ha ...   cadastra uma tomada (a Tapo se cadastra no painel)
    --set plug-role "Nome" pc|outro               função da tomada
    --set plug-remove "Nome"                      remove uma tomada

Com valor ausente ou inválido, `--set <chave>` mostra o formato daquela chave; `--set` sem chave lista as chaves. Os comandos usam o mesmo banco e as mesmas configurações do painel.

## Teste geral e relatório

    testar-tudo.cmd           (terminal como administrador; 3 a 6 minutos)
    testar-tudo.cmd -SemWinD  (sem simular o atalho Win+D)

Compila tudo, roda os autotestes do núcleo (ciclo, curva da fonte, bandeiras, tomadas, várias tomadas, função da tomada, diagnóstico e recuperação do histórico, fontes do painel, modo Notebook), um teste funcional com banco temporário, o autoteste do painel (janela aberta sozinha por 1 a 2 minutos: não mexa nela) e lê uma **cópia** do seu banco real. No final gera `relatorio-teste-AAAAMMDD-HHMMSS.txt` na pasta, com o resumo, as falhas, o ambiente, os avisos de compilação e a saída bruta de qualquer falha. O relatório deve terminar com todas as verificações em OK.

## Segurança das senhas e tokens
- A senha e o e-mail da conta TP-Link (Tapo) e o token do Home Assistant ficam **criptografados** no banco com o DPAPI do Windows. Só o mesmo usuário do Windows, no mesmo PC, consegue abrir (no arquivo aparece só `enc1:...`).
- Se o banco for levado para outro PC ou usuário, o programa avisa e você informa a senha de novo em *Tomadas*. O histórico de consumo não é afetado.
- O endereço IP, o nome da tomada e o nome do sensor não são criptografados.

## Pastas
    data/      cpus_*.json (tabela de TDP; todos os arquivos cpus_*.json são carregados); cpus_intel.csv é a fonte editável da tabela Intel
    src/       Core (modelos, estimativa, coleta, tomadas, conta), Sensors (hardware), Data (SQLite), Tapo (tomada TP-Link),
               Cli (comandos e autotestes), Desktop (painel); Desktop\Assets guarda os ícones e logos (veja Assets\LEIA-ME.txt)
    installer/ PowerMonitor.iss (script do Inno Setup); o gerar-instalador.cmd cria installer\publicado e installer\saida
    tools/     gerar_json.py, gerar_json_intel.py (CSV para JSON) e cpus_referencia.py
    STATUS.txt e CORRECOES-*.txt   situação do projeto e histórico de alterações

## Avisos
- Sem tomada, o valor é uma **estimativa aproximada**. Só a tomada inteligente dá o valor exato.
- A tomada informa Wh inteiros por hora, então o consumo de espera do PC desligado (1 a 2 Wh por hora) não entra no histórico recuperado.
- O histórico guardado na tomada alcança 7 dias hora a hora e até 3 meses pelo total diário; um buraco maior que isso não é recuperado. Nos dias antigos só há o total do dia, sem detalhe por hora.
