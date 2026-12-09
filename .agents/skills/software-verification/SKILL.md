---
name: software-verification
description: >-
  Escolhe e aplica verificações proporcionais ao risco de alterações de software.
  Usa ao implementar ou rever funcionalidades, corrigir regressões, refatorar
  APIs, migrar código, avaliar lacunas de testes ou melhorar o feedback da CI e
  de produção. Abrange tipos, análise estática, testes, métodos formais e runtime.
---

# Verificação de software

Torna o caminho correto o mais fácil de seguir. Quando uma regra for objetiva, exprime-a no código ou numa verificação executável. Usa o mecanismo mais rápido que detete de forma fiável a falha em causa. Combina mecanismos quando cada um cobre um modo de falha diferente.

## Delimitar a alteração

1. Identifica os pontos de entrada, os consumidores afetados e o comportamento a preservar. Formula as invariantes em termos concretos, como «repetir um pedido com a mesma chave produz um único efeito».
2. Considera os modos de falha relevantes, incluindo dados antigos, entradas inválidas, falhas parciais, tentativas repetidas e concorrência. Ajusta a verificação ao impacto, à probabilidade e ao custo de recuperação.
3. Consulta as regras do repositório, os comandos locais e as verificações da CI. Reutiliza a infraestrutura existente e aplica apenas as técnicas que respondem a um risco identificado.

## Escolher onde impor cada regra

### Estrutura da base de código

- Usa o sistema de tipos para tornar estados inválidos irrepresentáveis. Aplica uniões discriminadas, tipos de refinamento ou tipos validados conforme a linguagem. Valida dados externos quando entram no sistema e passa daí em diante o tipo que representa o valor validado.
- Refatora para reunir cada invariante num módulo com interface pequena e fronteiras claras. Dá aos consumidores uma única forma suportada de executar a operação.
- Em alterações mecânicas transversais, usa codemods que operem sobre a árvore sintática ou o modelo semântico. Inspeciona o diff e confirma os locais alterados com o compilador ou com os testes relevantes.
- Remove código morto e APIs antigas depois de confirmar os consumidores, incluindo referências indiretas por configuração, reflexão ou integrações externas. Preserva os compromissos de compatibilidade aplicáveis à alteração.

### Análise estática

- Corre o verificador de tipos, o linter e o formatador configurados para o projeto. Usa uma regra de lint específica quando o padrão proibido for recorrente e reconhecível com precisão.
- Usa verificações de arquitetura para fazer cumprir fronteiras de importação e regras de dependências. Usa detetores de código morto e de exportações sem uso para encontrar candidatos a remoção e confirma casos com resolução dinâmica.

### Testes

- Prefere testes de integração pelos pontos de entrada reais e reserva testes de ponta a ponta para fluxos críticos que atravessam o sistema. Usa testes unitários quando uma regra isolada puder ser testada com precisão e baixo custo.
- Para saídas estáveis e relevantes para o consumidor, usa snapshots, expect tests ou golden files. Revê as diferenças e normaliza só os campos cuja variação é intencional.
- Para espaços de entrada amplos, usa testes baseados em propriedades ou fuzzing. Guarda a seed ou o contraexemplo reduzido para reproduzir falhas.
- Para sequências e transições de estado, compara a implementação com um modelo simples. Para migrações ou reimplementações, compara os resultados de ambas sobre as mesmas entradas e valida divergências contra o contrato. Em fronteiras entre componentes ou serviços, testa o contrato observado por cada lado.
- Quando houver dúvidas sobre a eficácia de uma suite, usa testes de mutação dirigidos aos comportamentos importantes. Analisa as mutações sobreviventes e distingue uma lacuna real de uma alteração com comportamento equivalente.

### Métodos formais

- Para invariantes críticas, escreve a propriedade, o domínio e as hipóteses antes de escolher uma ferramenta. Usa model checking com TLA+ para protocolos e concorrência, um solver SMT como Z3 para restrições decidíveis, ou Lean ou Coq quando a garantia exigir uma prova mecanizada.
- Usa design by contract para tornar explícitas as pré-condições, pós-condições e invariantes. Escolhe verificação estática ou em runtime conforme a propriedade e as ferramentas disponíveis.
- Regista o alcance da evidência. Uma exploração limitada demonstra o resultado no modelo e nos limites explorados. Uma prova vale para a especificação e as hipóteses formalizadas. Verifica a correspondência entre o modelo e a implementação.

### Runtime e produção

- Usa asserções, invariantes executáveis ou monitorização em runtime para propriedades que dependem do estado real. Liga as falhas a métricas e traces que permitam diagnosticar o fluxo afetado.
- Usa simulação determinística ou gravação e reprodução quando o erro depender da ordem de eventos, relógio, rede ou falhas parciais. Conserva a informação necessária para repetir a execução.
- Quando a validação em produção fizer parte da alteração, usa feature flags ou canários conforme os mecanismos do projeto. Define os sinais de sucesso e a condição de reversão antes da exposição.

## Encurtar o ciclo de feedback

1. Corre primeiro a verificação mais rápida que consiga distinguir sucesso da falha relevante. Para regressões, confirma que a verificação falha perante o defeito quando for viável. Depois, corre as verificações mais amplas exigidas pelo risco e pelo repositório.
2. Usa os mesmos comandos localmente e na CI quando possível. Mantém entradas, versões e seeds explícitas, com builds herméticas e reproduzíveis e execução em ambientes isolados. Usa gates para verificações fiáveis e adequadas ao tempo de feedback. Reserva as mais demoradas para a fase em que conseguem informar uma decisão.
3. Para alterações a agentes, prompts ou skills, usa evals com tarefas representativas e critérios observáveis. Automatiza a avaliação de efeitos verificáveis e encaminha os casos de julgamento para revisão.

## Usar julgamento onde é preciso

Reserva regras, skills, prompts e revisão para interpretação da intenção, escolhas de produto, exceções e compromissos que as ferramentas não conseguem decidir. Quando encontrares uma regra repetida que possa ser decidida por uma máquina, exprime-a como uma restrição ou verificação dentro do âmbito autorizado.

Ao entregar, indica as verificações que executaste e os resultados observados. Identifica as lacunas de verificação que afetam a confiança e os pressupostos relevantes para interpretar os resultados.
