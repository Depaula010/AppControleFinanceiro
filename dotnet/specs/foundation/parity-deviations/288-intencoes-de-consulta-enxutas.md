# Desvio 288 — Intenções de consulta enxutas

- **Estado:** implementado; aprovado pelo Rafael em 2026-12-23
- **Features afetadas:** 012 (WhatsApp), 010 (lista de intenções do prompt), 013 (o snapshot do check-in deixa de servir a intenção)
- **Severidade:** mudança de comportamento

## Comportamento anterior
Várias intenções de consulta se sobrepunham (`Listar Contas` x `Consulta Saldo`, `Consulta Reserva` x `Consulta Detalhes Reserva`, `Consulta Categoria Específica` x `Consulta Período`). "Contas fixas" mostrava só as não pagas, "Contas Atrasadas" era o snapshot do check-in (inclui o que vence hoje) e "todas as contas" incluía receitas.

## Comportamento novo (.NET)
Os nomes internos `Consulta Contas Fixas`, `Consulta Todas Contas`, `Contas Atrasadas`, `Consulta Reserva`, `Consulta Saldo` e `Consulta Período` continuam; mudam descrições, exemplos, consultas e textos. As frases antigas continuam funcionando.

- **"minhas despesas fixas":** agendamentos ativos `FIXO` e `LEMBRETE_VARIAVEL`, pagos e pendentes do mês (anual só no mês dele; semanal, quinzenal e diário contam como pagos quando há lançamento do agendamento no mês e não há ocorrência pendente até o fim do mês). Status pela data do vencimento; cartão aparece "na fatura", nunca "ATRASADO".
- **"despesas atrasadas":** tudo não pago com vencimento há 1 dia ou mais (fixas, lembretes, parceladas) e faturas vencidas com valor. Olha até `hoje − 30`; contínuos sem limite. Despesa fixa no cartão não conta. A intenção deixa de usar o snapshot do check-in.
- **"todas as minhas despesas":** todo o cadastro de despesas (fixas, parceladas, variáveis), sem filtro de mês; `DIARIA` aparece na lista.
- **Início do agendamento:** vencimento anterior a `data_inicio` não existe (como em "vence hoje/amanhã/semana"): não aparece em "despesas atrasadas" nem, se não pago, como pendente em "despesas fixas" (fica em "sem vencimento neste mês" e fora dos totais). Uma ocorrência já quitada continua em "pagas".
- Receitas (grupo `Renda`, ou macro `Receitas Gerais` do grupo `Geral`) ficam fora das três listas.
- **"qual meu saldo?"** absorve "quais contas tenho?" (`Listar Contas` removida).
- **"minha reserva"** junta resumo e itens (`Consulta Detalhes Reserva` removida; o nome `Consulta Reserva` fica).
- **Categoria:** `Consulta Categoria Específica` foi fundida em `Consulta Período`: categoria sem período dito é o mês atual, com o mesmo texto de antes.
- **`Ajustar Saldo Inicial`** removida.
- "vence hoje", "vence amanhã" e "vence essa semana" não mudam.

## Check-in noturno
`despesa` e `reserva` entram em `MessageIntent.EscapeKeywords` (31 → 33), para "despesas atrasadas" e "minha reserva" escaparem da sessão. É a única mudança no check-in (SQL e texto iguais). Como a comparação é por palavra inteira (com plural simples), uma resposta ao check-in que contenha essas palavras (ex.: "confirmar as despesas") passa a encerrar a sessão sem confirmar nada; "ok", números, "depois" e "não" não são afetados.

## Impacto nos clientes
Nenhuma rota, campo JSON, status ou migration muda. Só o texto e o roteamento do WhatsApp/Telegram. A chave do cache do Gemini inclui o hash do prompt, então os prompts novos valem já no deploy.
