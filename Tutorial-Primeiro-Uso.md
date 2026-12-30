# PowerMonitor — Tutorial de primeiro uso

**Tempo de leitura:** cerca de 10 minutos.
**Para quem é:** quem acabou de instalar o PowerMonitor e quer deixar ele medindo certo já no primeiro dia.
**O que você vai precisar em mãos:** a conta de luz mais recente e, se for usar tomada inteligente, o endereço IP dela (ou o celular com o app da tomada para descobrir).

> Os nomes de botões e campos abaixo são os que aparecem no programa. Não há botão "Salvar" dentro de **Configurações**: ao sair de um campo, o valor já fica gravado. Só a janela **Tarifa e impostos** tem os botões **Cancelar** e **Salvar**.

---

## Antes de começar: instalar e abrir pela primeira vez

1. Rode o **instalador** (`PowerMonitor-Setup.exe`) como administrador, ou, no PC onde está o código, o `instalar.cmd` (também como administrador). O programa fica em `C:\PowerMonitor`, com atalhos na Área de Trabalho e no Menu Iniciar.
2. Abra o PowerMonitor pelo atalho. Na primeira abertura ele já começa a medir — o banco e as configurações ficam em `%LOCALAPPDATA%\PowerMonitor` e não são apagados nas atualizações.
3. Se aparecer no topo do painel o aviso *"Os valores mostrados aqui são estimados por software e podem diferir do consumo real…"*, é normal: é o programa dizendo que ainda não há tomada medindo o PC. Você pode clicar em **Configurar tomada** para ir direto ao passo 2, ou em **Entendi** para fechar o aviso e continuar.


---

## 1. O que o PowerMonitor faz — e a diferença entre medido e estimado

O PowerMonitor mostra quanto o seu PC (e outros aparelhos, se você quiser) consome de energia, em watts agora, em kWh e em reais, com os impostos e a bandeira da sua conta de luz. Ele guarda o histórico e projeta o custo do mês.

Ele consegue esse número de **duas formas**, e é importante saber qual é a sua:

- **Medido — com tomada inteligente.** Uma tomada com medição (Tapo, Shelly, Tasmota ou via Home Assistant) mede o consumo de verdade, em watts. É o valor exato.
- **Estimado — por software, sem tomada.** O programa calcula a partir da CPU, da placa de vídeo, do resto do PC e da eficiência da fonte (ou do carregador, no notebook). É uma **estimativa aproximada**: serve para acompanhar e comparar, mas pode diferir do consumo real em dezenas de por cento.

As duas formas nunca se misturam: um dia é estimado, medido ou parte de cada (dia "híbrido"), e o painel mostra isso com cores — laranja para estimado, verde para medido. Se você puder, use uma tomada no PC: é o único jeito de ter o valor exato.

---

## 2. Escolher como medir: cadastrar uma tomada ou ficar na estimativa

### Se você tem uma tomada inteligente

1. No topo do painel, clique em **Tomadas**. Abre a janela **Tomadas inteligentes**.
2. Em **Nome da tomada**, dê um nome curto, por exemplo `Computador` ou `Monitor` (no máximo 30 letras).
3. Em **Tipo de tomada**, escolha o tipo da sua:
   - **Shelly (leitura direta)** ou **Tasmota (leitura direta)**
   - **TP-Link Tapo P110 (conta TP-Link, leitura direta)**
   - **Home Assistant (Tuya e outras)**
4. Em **Função da tomada**, deixe **Mede o PC** se a tomada alimenta o computador. Se ela alimenta outro aparelho (monitor, roteador, geladeira…), escolha **Outro aparelho (monitor, roteador, geladeira...)** — o consumo soma ao do PC, sem contar em dobro.
5. Preencha os dados conforme o tipo:
   - **Shelly ou Tasmota:** informe o **Endereço IP da tomada**. Não sabe o IP? Clique em **Detectar na rede** e escolha a tomada na lista que aparecer.
   - **Tapo P110:** informe o **Endereço IP da tomada** (só o IP da rede de casa, ex.: 192.168.1.50, sem porta e sem nome), o **E-mail da conta TP-Link (o mesmo do app Tapo)** e a **Senha da conta TP-Link**. A leitura é pela rede local, sem nuvem. O e-mail e a senha ficam criptografados neste PC — só o seu usuário do Windows consegue abrir. Se a tomada for antiga e o programa avisar que ela só responde pelo protocolo antigo, a leitura para por segurança: edite a tomada e marque **Permitir protocolo antigo** só se ela for antiga mesmo e você confiar na sua rede.
   - **Home Assistant:** informe o endereço do Home Assistant (por exemplo, `http://IP:8123`), o **Token de acesso do Home Assistant** (no Home Assistant: seu perfil, no canto inferior esquerdo, aba **Segurança**, **Tokens de acesso de longa duração**, **Criar token**) e a **Entidade do sensor de potência** (por exemplo, `sensor.tomada_pc_current_consumption` — é o sensor em W, "Consumo atual", da sua tomada, em **Configurações → Dispositivos e serviços**). O token também fica criptografado neste PC.
6. Clique em **Testar leitura**. Se a leitura voltar com watts, está funcionando. Clique em **Salvar**.
7. A tomada aparece na **linha de tomadas** do painel, com uma bolinha: **verde** = respondendo; **cinza** = sem resposta. A partir daí o PC passa a ser medido, e o selo do painel muda para **Medido** (verde).
8. Se for uma **Tapo** e ela tiver histórico guardado que o PowerMonitor ainda não tem, o programa mostra o período e o total encontrados e pergunta se você quer restaurar. Os últimos 7 dias vêm hora a hora; os dias anteriores, até 3 meses atrás, vêm pelo total do dia. Se escolher **Agora não**, dá para restaurar depois em **Tomadas**, selecionando a tomada e clicando em **Restaurar histórico**.


### O monitor: medido, estimado ou sem medir

Com uma só tomada medindo o PC, o programa pergunta sobre o monitor (não aparece no modo Notebook: a tela já entra na estimativa) — abre a janela **Monitor** ("Só há uma tomada medindo o PC. O monitor está nessa tomada?"):

- **Está na tomada (medido):** o monitor está na mesma tomada do PC e o consumo dele já vem junto na leitura. Nada muda.
- **Não está — informar o consumo (estimado):** o monitor entra na conta com um valor fixo, somado enquanto o PC estiver ligado. Em **Consumo do monitor (W)**, digite de **1 a 150 W** — a janela sugere **~20 W**, o típico de um monitor de 27" (o Dell SE2726HG, por exemplo, é 19,7 W típico).
- **Não medir o monitor:** o monitor não entra na conta.

Onde ver o consumo do monitor: na etiqueta atrás dele, no manual ou na página de especificações do fabricante. Use sempre o valor **típico (em operação)** — nunca o máximo: a etiqueta costuma trazer só o máximo (no Dell SE2726HG, a etiqueta diz 40 W, mas o típico é 19,7 W).

No painel, o monitor estimado ganha a linha própria **Monitor (estimado)** e o selo vira **Híbrido** (roxo) quando o total mistura medido e estimado. Para mudar a escolha depois: engrenagem → botão **Monitor estimado**.

### Se você não tem tomada (estimativa por software)

Não precisa fazer nada: o programa já estima o PC sozinho. Só saiba que o número é aproximado e que o aviso no topo do painel vai continuar aparecendo — é o lembrete disso. Você pode cadastrar uma tomada depois, quando quiser, pelo mesmo botão **Tomadas**. Na janela **Tomadas inteligentes** há o botão **Comprar tomada**: ele mostra 3 tomadas com medição de energia (Tapo P110, Ekaza e kit Tuya) com o link da Shopee — os links são de afiliado, e comprar por eles ajuda o programa sem custar nada a mais.

---

## 3. Desktop ou Notebook — deixe no Automático

1. Clique na **engrenagem** no topo do painel. Abre o painel de configurações, com a seção **Conta de luz e fonte do PC**.
2. Em **Tipo de computador**, deixe **Automático** (o padrão). O programa descobre sozinho pelo diagnóstico se o computador é um notebook (chassi e bateria) ou um desktop.

O que muda em cada modo:

- **Desktop:** aparecem **Potência da fonte (W)**, **Certificação da fonte** (Bronze, Silver, Gold, Platinum, Titanium ou White) e **Eficiência fixa (%)**. Preencha a potência que está escrita na sua fonte e a certificação dela. Se não souber a eficiência, deixe o valor que já estiver lá.
- **Notebook:** somem os campos da fonte e aparecem **Potência do carregador (W, opcional)** — só informação, não entra no cálculo —, **Eficiência do carregador (%)** (padrão 85%), **Tamanho da tela (polegadas)** (por exemplo, `14`, `15,6` ou `17,3`), **Estimar a tela pelo brilho** (deixe marcado) e **Não contar consumo na bateria** (deixe marcado: na bateria, o consumo não entra na conta de luz).
- Trocar o modo vale na hora, sem reiniciar o programa.


---

## 4. Tarifa: quanto custa o seu kWh

1. No topo do painel, clique em **% Impostos**. Abre a janela **Tarifa e impostos**.
2. Escolha uma das duas formas:
   - **Pelos itens da conta** (recomendado): o programa soma a tarifa com ICMS, PIS/COFINS e bandeira, como na conta.
   - **Valor final do kWh**: você informa um único valor já com tudo incluído. Nesse caso, a bandeira é ignorada.
3. Se escolheu **Pelos itens da conta**, preencha, com a conta de luz em mãos:
   - **Tarifa sem tributos (R$/kWh):** some os valores da coluna **Tarifa Unit.** dos itens **TUSD** e **TE** da conta.
   - **ICMS (%):** a alíquota da coluna **Alíquota ICMS** da conta.
   - **PIS e COFINS somados (%):** some as duas alíquotas do quadro de tributos da conta.
   - **Bandeira tarifária:** a bandeira não se preenche aqui — veja a conta para saber qual bandeira está em vigor neste mês e depois escolha a cor nos ícones de bandeira, no rodapé da seção **Histórico** (abaixo).
4. Confira o quadro **Valor usado nos cálculos**: ele mostra o preço final por kWh que o programa vai usar. Se o número parecer absurdo (por exemplo, R$ 10,00 por kWh), revise os campos — o erro mais comum é digitar a tarifa com vírgula no lugar errado.
5. Clique em **Salvar**.

**Atalho — importar a conta em PDF:** em vez de digitar os valores à mão, na janela **Tarifa e impostos** clique em **Importar da conta (PDF)** e escolha o PDF da conta de luz. O programa lê a tarifa, o ICMS, o PIS/COFINS, a bandeira e as datas de leitura, mostra tudo na tela de conferência para corrigir e só salva ao confirmar (o PDF não é guardado). Vale para as 40 distribuidoras suportadas; se a sua não for reconhecida, preencha à mão como acima.

### A bandeira do mês

No rodapé da seção **Histórico**, ao lado dos números de **Consumo do mês**, **Custo do mês** e **Média diária**, há três ícones de bandeirinha: **verde**, **amarela** e **vermelha**.

- **Um clique** no ícone ativa a bandeira do mês.
- Na **amarela**, **duplo clique** abre a janela para definir o valor dela.
- Na **vermelha**, o clique escolhe o **patamar I ou II**, e o **duplo clique** define os valores.
- Valores de referência da ANEEL, sem tributos: amarela R$ 0,01885; vermelha patamar I R$ 0,04463; vermelha patamar II R$ 0,07877 por kWh. (Na conta, a ANEEL divulga por 100 kWh: divida por 100.)
- Se você informou o kWh como **Valor final**, a bandeira é ignorada nos cálculos.


---

## 5. Ciclo de leitura: as datas da sua conta

Ainda em **Configurações**, na mesma seção **Conta de luz e fonte do PC**:

1. Em **Leitura atual da conta**, digite a data da última leitura da conta, no formato `dd/mm/aaaa` (por exemplo, `20/11/2026`).
2. Em **Próxima leitura prevista**, digite a data da próxima leitura, no mesmo formato.
3. Pronto: o período do ciclo vai do dia seguinte à leitura anterior até a próxima leitura. Quando a data passar, o programa avança sozinho com 30 dias estimados até você informar as novas datas.

Sem essas datas, o programa não sabe onde começa e termina o seu mês de conta — os cartões de **Hoje** e do período ficam certos no dia, mas o **Ciclo** não fecha com a conta.

---

## 6. Onde acompanhar: painel, widget, bandeja e histórico

### O painel

- **Agora:** os watts neste instante. **Esta hora**, **Hoje** e o cartão do período (**Mês** ou **Ciclo**): kWh e R$ do período, com a projeção do ciclo.
- **Barra de fontes**, no topo: **Geral** (soma de tudo), **Estimado** (só o PC estimado) e **Medido** (soma das tomadas). O **Estimado** só aparece enquanto o PC está sendo estimado; o **Medido**, quando há tomada visível.
- **Selo** ao lado da engrenagem: **Estimado** (laranja), **Medido** (verde) ou **Híbrido** (roxo — quando o total mistura medido e estimado: PC estimado + tomadas medindo outros aparelhos, ou PC medido + monitor estimado).
- **Consumo por hora, hoje:** o gráfico do dia, com as barras em laranja (estimado) e verde (medido).
- **Tour guiado:** na primeira abertura, depois da janela de boas-vindas, o painel mostra um tour que destaca cada parte com uma explicação curta — incluindo o passo do monitor, que pergunta como medir o monitor (só no modo Desktop; no Notebook esse passo não aparece). Dá para ver de novo no botão **Ver o tour de novo** do painel da engrenagem.

### Widget e bandeja

- O botão **Widget**, no topo do painel, mostra ou esconde o widget flutuante: watts, custo por hora e custo de hoje. O selo ao lado dos watts diz o tipo da medição: **Medido** (tudo por tomada), **Híbrido** (parte medida, parte estimada) ou **Estimado** (tudo por software). Com o botão direito no widget há a opção **Ficar sempre à frente das janelas**.
- Fechar a janela com o **X não fecha o programa**: ele some para a bandeja e a medição continua. No menu do ícone da bandeja há **Abrir painel**, **Mostrar widget**, **Iniciar com o Windows** e **Sair**. Ative **Iniciar com o Windows** se quiser que ele comece a medir sozinho ao ligar o PC.

### Histórico

Abaixo do painel, a seção **Histórico** mostra o calendário com os botões **Mês**, **Ciclo** e **Ano**. Cada dia mostra kWh e R$, com uma bolinha de origem:

- **laranja** = estimado pelo programa;
- **verde** = medido pela tomada;
- **azul** = recuperado da tomada (a Tapo guarda 7 dias hora a hora e até 3 meses pelo total diário; o programa só restaura depois do seu sim e completa o que faltou enquanto estava fechado);
- **vazia** = sem medição.

Clique em um dia para ver o consumo **hora a hora**. Em janela larga (1320 px ou mais) aparecem também os cartões de **Consumo por dia**, **Comparação com o período anterior**, **Simulação da conta por bandeira** e **Consumo por fonte**.

### O que significa "parcial" e "Na bateria"

- **Parcial:** a leitura veio com dados incompletos ou divergentes — por exemplo, sem brilho informado, sem taxa de carga/descarga, ou, na bateria, com o consumo estimado divergindo da descarga medida. O painel avisa com o texto *"(parcial: dados incompletos ou divergentes da descarga — veja o diagnóstico)"*. O valor continua sendo mostrado, mas não confie nele como exato.
- **Na bateria (notebook):** a linha *"Na bateria: X W internos — não entra na conta de luz"* mostra o que o notebook está puxando da bateria. Esse consumo **não soma** no Hoje, no Mês nem no Ciclo — a conta de luz só conta o que vem da tomada. Na bandeja e no widget, o valor na bateria aparece com o custo por hora zerado.

### Diagnóstico do computador

Em **Configurações**, o botão **Diagnóstico do computador** mostra o que este computador informa ao programa: tipo de chassi, potência da CPU e da placa de vídeo, bateria, brilho e sensores da placa-mãe, com o estado de cada leitura. É só leitura e atualiza a cada 3 s. No notebook aparece também a linha **Calibração** (veja o passo 7).

### Atualizações automáticas

O programa verifica sozinho se há versão nova no GitHub (no máximo 1 vez por dia, em segundo plano). Se houver, ele avisa e pergunta se você quer baixar e instalar — o instalador atualiza por cima e **mantém o histórico**. Dá para verificar na hora em **Configurações**, no botão **Verificar atualizações**. Sem internet, ele só não verifica e segue normal.

---

## 7. Se algo parecer errado

| Sintoma | O que pode ser | O que fazer |
|---|---|---|
| Watts em **0** no notebook | Se estiver **na bateria**, é o comportamento certo: a parede é 0 para a conta, e o consumo interno aparece na linha *"Na bateria: … W internos"*. | Se estiver **na tomada** e continuar 0, abra o **Diagnóstico do computador** e veja se a CPU, a bateria e o brilho estão disponíveis. |
| Estimativa muito diferente do que a tomada mede (ou da descarga, na bateria) | A estimativa é aproximada por natureza. Na bateria, a divergência marca a leitura como **parcial**. | Use uma tomada no PC para ter o valor exato. No notebook, a **calibração pela bateria** aprende o erro com o tempo (abaixo). |
| Tomada com bolinha **cinza** (sem resposta) | A tomada não respondeu — IP mudou, Wi-Fi caiu ou ela está desligada. | Confira o IP em **Tomadas** (use **Detectar na rede** para reencontrá-la). O programa tenta de novo sozinho; não precisa reinstalar nada. |
| O custo parece errado | Tarifa, ICMS, PIS/COFINS ou bandeira com valor errado — ou as datas de leitura. | Refaça o passo 4 com a conta em mãos e confira o quadro **Valor usado nos cálculos**. Mudar a tarifa não altera o passado: cada registro guarda a tarifa da hora em que foi gravado. |
| O **Hoje** não soma o tempo na bateria | É o comportamento certo: o tempo na bateria fica fora do kWh e do custo. | Nada a fazer — é assim que a conta de luz funciona. |

### A calibração pela bateria (notebook, Etapa C)

Quando o notebook está na bateria, a taxa de descarga é a medida real do consumo — e o programa usa isso para aprender o erro do "resto" (placa-mãe, RAM, discos, ventoinhas). Funciona sozinho, sem você fazer nada:

- Deixe o notebook **na bateria, em uso normal**, por um tempo. A cada período de descarga estável (60 s ou mais), o programa coleta uma amostra.
- Com **20 amostras válidas**, a mediana delas vira o resto calibrado, e a estimativa passa a fechar melhor com a descarga. O diagnóstico mostra a linha *"Calibração: resto estimado X W → calibrado Y W (N amostras)"*; antes disso, *"sem calibração ainda"*.
- Para recomeçar do zero, use o botão **Redefinir calibração** em **Configurações** (só aparece no modo Notebook).
- Uma limitação: a calibração só aceita amostras em que a CPU é lida de um **sensor** de potência. Em notebooks cuja CPU só é estimada (por uso × TDP, sem sensor), a coleta não anda — nesse caso, a linha fica em *"sem calibração ainda"* e isso é o comportamento esperado, não um erro.

---

## 8. Checklist final da primeira instalação

Marque cada item antes de considerar a instalação pronta:

- [ ] **Modo de medição escolhido:** tomada cadastrada e com bolinha verde (ou, sem tomada, ciente de que o valor é estimado e aproximado).
- [ ] **Tipo de computador conferido:** em **Automático**, o modo resolveu certo (Notebook no notebook, Desktop no desktop) e os campos certos apareceram.
- [ ] **Tarifa conferida:** **Tarifa sem tributos**, **ICMS** e **PIS e COFINS** preenchidos, bandeira do mês ativada, e o quadro **Valor usado nos cálculos** mostrando um valor plausível por kWh.
- [ ] **Ciclo informado:** **Leitura atual da conta** e **Próxima leitura prevista** preenchidas com as datas da conta.
- [ ] **Painel vivo:** o **Agora** mostra watts, o **Hoje** já acumula kWh e R$, e o widget ou a bandeja estão como você prefere (com **Iniciar com o Windows** ativado, se quiser medir desde que o PC liga).

Se todos os 5 itens estão marcados, está pronto: deixe o programa medindo e volte amanhã para ver o primeiro dia completo no **Histórico**. Qualquer coisa estranha, o **Diagnóstico do computador** é o primeiro lugar para olhar.

---

*PowerMonitor 13.26 (Etapas B e C). Se algum nome de botão ou campo estiver diferente na sua versão, vale o que está na tela — e avise, para o tutorial ser corrigido.*
