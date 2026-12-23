# Desvio 289 — Com o Redis fora, o webhook processa a mensagem (não a trata como repetida)

- **Estado:** implementado; aguardando aprovação do Rafael (vale a aprovação do PR)
- **Features afetadas:** 012 (WhatsApp)
- **Severidade:** correção do desvio 259

## Comportamento atual
O `ICache` é fail-open: com o Redis fora, `SetIfNotExistsAsync` devolve `false` sem lançar. O deduplicador lia esse `false` como "id já visto" e o `POST /webhook-whatsapp` respondia 200 com `resposta` vazia para **toda** mensagem com `message_id`, sem processar nada. O desvio 259 já pedia o contrário ("Redis fora processa").

## Comportamento proposto (.NET)
A mensagem só é repetida se a marca não pôde ser gravada **e** a chave existe (`ExistsAsync`, que devolve `false` com o Redis fora). O mesmo vale para o Redis que responde mas recusa gravação. Com o Redis fora não há deduplicação: um reenvio do bot é processado de novo.

`SetIfNotExistsAsync` não muda: os locks dos jobs, dos alertas de calendário e da confirmação de transação continuam como estão.

## Impacto nos clientes
Nenhuma rota, campo ou status muda.
