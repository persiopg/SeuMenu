# Mensalidade no cartão (Mercado Pago)

Depois dos 14 dias de teste, o lojista escolhe em **Meu plano**:

| Plano | Cartão de crédito | Pix |
|---|---|---|
| Mensal | Sim, cobrado sozinho todo mês | Não |
| Anual | Sim, cobrado de uma vez e renovado sozinho | Sim, você confirma em **Lojistas > Recebi** |

Sem a chave configurada, o cartão fica desligado e tudo continua no Pix manual.

## 1. Prepare a conta

1. No Mercado Pago, conclua a **verificação de dados** da conta. Sem ela não dá para criar assinaturas no Brasil.
2. Confira a taxa de assinaturas em **Seu negócio > Custos**.
3. Em [Suas integrações](https://www.mercadopago.com.br/developers/panel/app), crie uma aplicação do tipo **Assinaturas**.

## 2. Teste sem dinheiro de verdade

1. Na aplicação, em **Contas de teste**, crie duas contas do Brasil: uma de **vendedor** e uma de **comprador**.
2. Entre com a conta de vendedor de teste, crie uma aplicação nela e copie o **Access Token de produção** dessa conta de teste. Assinaturas não têm credencial de teste própria.
3. No seu computador:

```
dotnet user-secrets set "MercadoPago:AccessToken" "o token" --project src/MenuD.Web
```

4. Reinicie o site, entre como lojista e abra **Meu plano**. Informe o e-mail da conta **compradora** de teste.
5. Na página do Mercado Pago, use um [cartão de teste](https://www.mercadopago.com.br/developers/pt/docs/subscriptions/additional-content/your-integrations/test/cards) com o nome `APRO` (aprovado) ou `FUND` (recusado).

O botão de voltar do Mercado Pago leva para `Email:SiteUrl` (o site publicado). No computador, volte à mão para **Meu plano**.

**Nunca** coloque o token no Git nem mande por mensagem.

## 3. Ligue de verdade

No servidor, preencha `MERCADOPAGO_ACCESS_TOKEN` no `.env` com o Access Token de **produção da sua conta** e rode `docker compose up -d`. Antes de divulgar, faça uma assinatura real e cancele depois.

## Como funciona por dentro

- O lojista digita o cartão na página do Mercado Pago. O Menu-D guarda só o número da assinatura.
- Cadastrou antes de o teste acabar: a primeira cobrança é no dia do vencimento. Depois de vencido: na hora.
- O site **consulta** o Mercado Pago quando o lojista abre Meu plano e a cada 30 minutos. Não usa webhook, então não há nada para configurar lá.
- Só pagamento `approved` avança o vencimento, e cada um entra uma vez só.
- Cartão recusado: a loja segue por 7 dias e depois para de receber pedidos. O lojista cadastra outro cartão em Meu plano.
- Trocou o plano no admin: as próximas cobranças mudam sozinhas. A diferença do mês atual não é cobrada.
- Com cartão ativo, o admin não deixa desativar a loja nem trocar entre mensal e anual. Cancele a assinatura em **Lojistas** antes.
- **Estorno e contestação** não mudam o vencimento: confira no Mercado Pago e ajuste a data em Lojistas.
