# Plano: mensalidade por Pix do Mercado Pago

Situação: planejado em 20/12/2026, nada programado ainda.

**Objetivo:** a loja se cadastra, usa os 7 dias grátis, paga e continua no ar sem ninguém conferir pagamento à mão.

## Como vai funcionar

1. Em **Meu plano**, o lojista clica em **Pagar com Pix** e vê o QR code e o copia e cola.
2. Ele paga no app do banco.
3. O Mercado Pago avisa o site. O site consulta o pagamento no Mercado Pago, registra e avança o vencimento.
4. A tela muda sozinha para "Pagamento recebido", o e-mail de recebido sai e a loja pausada volta a receber pedidos.

O botão **Recebi** do admin e o Pix manual continuam existindo. Sem a chave do Mercado Pago configurada, tudo funciona como hoje.

## O que o dono do Menu-D precisa fazer

- [ ] Ter uma conta no Mercado Pago com uma chave Pix cadastrada nela.
- [ ] Criar uma aplicação na área de desenvolvedores e pegar o Access Token **de teste**. Ele vai no user-secrets, nunca no chat nem no Git.
- [ ] Conferir a taxa do Pix em Seu negócio > Custos.
- [ ] Para valer de verdade: site no ar com HTTPS, Access Token de produção e a "assinatura secreta" do webhook.

O começo da programação não depende de nenhum desses itens. O teste com o Mercado Pago depende do token de teste.

## Decisões

| Pergunta | Resposta |
|---|---|
| O lojista pode escolher entre mensal e anual na hora de pagar? | **Sim** (confirmado em 20/12/2026). Hoje só o admin troca. |
| O lojista pode trocar de plano sozinho? | **Ainda não** (confirmado em 20/12/2026). Continua pelo suporte, porque exige acertar a diferença de valor. |
| Por quanto tempo vale cada QR code? | Sugestão: 24 horas. Depois é só gerar outro. |
| Quem paga a taxa? | Sugestão: o Menu-D. O preço do lojista não muda. |
| Como evitar vários testes grátis da mesma pessoa? | **Um teste por CPF ou CNPJ** (escolhido em 20/12/2026). |

## Etapas

### 1. Guardar as cobranças
- Nova tabela `StoreCharge`: loja, valor, plano, ciclo, vencimento a que se refere, número da order no Mercado Pago, código Pix, validade, situação (`Pending`, `Paid`, `Expired`, `Canceled`, `NeedsReview`) e datas.
- `StorePayment` ganha `ChargeId` opcional com índice único: a mesma cobrança nunca é registrada duas vezes, nem com avisos repetidos.
- Uma migration, só com acréscimos.

### 2. Falar com o Mercado Pago
- Pacote oficial `mercadopago-sdk`, API de **Orders** (a documentação chama a de Payments de "legacy").
- Interface `IPixGateway` (criar, consultar, cancelar), para os testes usarem uma versão falsa.
- Order `online`, `processing_mode: automatic`, `payment_method: pix / bank_transfer`, `external_reference` = Id da cobrança, `payer.email` = e-mail do lojista, `expiration_time` do pagamento = `P1D`.
- `X-Idempotency-Key` = Id da cobrança: uma falha de rede não cria duas.
- Configuração `MercadoPago:AccessToken` e `MercadoPago:WebhookSecret`, em `compose.yaml` e `.env.example`.

### 3. Regras (`BillingService`)
- **Gerar:** se já existe cobrança pendente, válida e com o mesmo valor, plano, ciclo e vencimento, reaproveita. Se algo mudou, cancela a antiga e cria outra.
- **Confirmar** (um único método, usado pelo aviso, pela tela e pela rotina): consulta a order e só aceita `processed` / `accredited`, com valor e `external_reference` iguais aos da cobrança.
- O pagamento usa valor, plano e ciclo **da cobrança**, não os atuais da loja.
- Se o vencimento da loja mudou no meio (ex.: o admin também clicou em Recebi), não avança de novo: marca `NeedsReview` e avisa o admin.
- Estorno ou contestação: avisa o admin, sem mexer no vencimento sozinho.

### 4. Receber o aviso
- `POST /webhooks/mercadopago`, evento "Order (Mercado Pago)".
- Valida a assinatura com o `WebhookSignatureValidator` do SDK. Inválida = 401.
- Nunca confia no conteúdo do aviso: usa só o número da order e consulta o Mercado Pago.
- Responde 200 também para aviso repetido. Se a consulta falhar, responde erro para o Mercado Pago tentar de novo.

### 5. Rede de segurança
- Com a tela aberta, o site consulta a cobrança a cada poucos segundos. Isso também permite testar no computador, onde o aviso não chega.
- Rotina a cada 30 minutos, dia e noite, confere as cobranças pendentes e as que acabaram de expirar. O `BillingReminderWorker` atual só trabalha das 8h às 20h, então essa parte fica fora desse limite.

### 6. Telas e e-mails
- **Meu plano:** botão de pagar, escolha mensal/anual, QR code, validade e confirmação na hora. Se o Mercado Pago falhar, mostra o Pix manual, se houver chave cadastrada.
- **Aviso de cobrança (e-mail e WhatsApp):** com o Mercado Pago ligado, leva para "Meu plano" em vez de mandar o Pix manual, que ninguém confirma sozinho. O rodapé "pode levar algumas horas" sai.
- **Admin:** em Cobrança e suporte, mostra se está configurado. No lojista, mostra se o pagamento foi automático ou manual, e os que precisam de conferência.
- **Política de privacidade:** informar que o e-mail do lojista vai para o Mercado Pago.

### 7. Um teste grátis por CPF ou CNPJ
- Campo obrigatório "CPF ou CNPJ" em `/cadastro`, com o motivo ao lado: "Usamos para liberar um teste grátis por pessoa ou empresa".
- Valida os dígitos verificadores, sem consultar a Receita. Aceita o CNPJ novo, com letras.
- Documento que já usou o teste: não cria a loja e mostra "Este CPF ou CNPJ já usou o teste grátis. Entre na sua conta ou fale com o suporte". O admin pode criar uma segunda loja para quem tem duas de verdade.
- `Store.Document` guarda o documento. Só o admin vê; o lojista não troca sozinho.
- Nova tabela `TrialUse`, com índice único, guarda só um código embaralhado do documento (HMAC com chave secreta do servidor). Ela continua valendo se a loja for apagada e barra dois cadastros ao mesmo tempo.
- O documento nunca vai para logs nem para o e-mail de loja nova.
- Lojas que já existem ficam sem documento e não são bloqueadas. O admin pode preencher.
- Limite de tentativas em `/cadastro`, para ninguém ficar testando documentos.
- Política de privacidade: informar que o documento é guardado, para quê e por quanto tempo.
- Testes: CPF e CNPJ válidos e inválidos, com e sem pontuação, CNPJ com letras, documento repetido, loja apagada, dois cadastros ao mesmo tempo.

### 8. Testes e publicação
- Testes automáticos: pagamento normal, aviso repetido, assinatura inválida, valor diferente, cobrança expirada, troca de plano com QR aberto, "Recebi" e Pix ao mesmo tempo, loja pausada que volta, Mercado Pago fora do ar.
- A migration e as telas também rodam no PostgreSQL de verdade: os testes em memória não pegam erro de fuso.
- No ambiente de teste, `payer.first_name = "APRO"` aprova a order sozinha.
- Em produção: um pagamento real de ponta a ponta antes de divulgar.
- Guia `docs/mercado-pago.md` com o passo a passo da conta, e a regra nova no README.

## Fica para depois

- Assinatura no cartão, com cobrança automática todo mês.
- Troca de plano pelo próprio lojista.
- Confirmação de e-mail no cadastro.
- Emissão de nota fiscal.

## Conferir ao programar

- Se o Mercado Pago aceita o Pix sem CPF e sem endereço. Se exigir CPF ou CNPJ, usar o do cadastro e informar isso na política de privacidade. O exemplo oficial não envia nenhum dos dois, mas um trecho da referência fala em endereço.
- Status da order com Pix pendente: a documentação mostra `action_required` com `waiting_transfer` em uma página e `waiting_payment` em outra. Tratar qualquer `action_required` como pendente.
- Se o SDK funciona no .NET 11 (ele declara .NET 8 ou mais novo).

## Documentação

- [Pix na API de Orders](https://www.mercadopago.com.br/developers/pt/docs/checkout-api-orders/payment-integration/pix)
- [Teste do Pix](https://www.mercadopago.com.br/developers/pt/docs/checkout-api-orders/integration-test/pix)
- [Status da order](https://www.mercadopago.com.br/developers/pt/docs/checkout-api-orders/payment-management/status/order-status)
- [Avisos (webhooks)](https://www.mercadopago.com.br/developers/pt/docs/checkout-api-orders/notifications)
- [SDK para .NET](https://github.com/mercadopago/sdk-dotnet) e [validação da assinatura](https://github.com/mercadopago/sdk-dotnet/blob/master/docs/webhooks.md)
