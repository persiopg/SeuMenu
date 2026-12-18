# Avisos por e-mail

O Menu-D envia os avisos de mensalidade por uma conta de e-mail sua (SMTP). Sem isso configurado, o site funciona normalmente e só não manda e-mail.

## 1. Escolha a conta

Para começar com poucas lojas, um **Gmail** resolve sem custo:

1. Ative a verificação em duas etapas na conta Google.
2. Crie uma **senha de app** em <https://myaccount.google.com/apppasswords>. É ela que vai na configuração, não a senha normal.

| Campo | Gmail |
|---|---|
| Host | `smtp.gmail.com` |
| Porta | `587` |
| Usuário e remetente | o seu endereço do Gmail |
| Senha | a senha de app |

Para enviar como `contato@menu-d.com.br`, use um serviço de envio que aceite o seu domínio e crie no Registro.br os registros SPF e DKIM que ele pedir. Sem eles, os avisos tendem a cair no spam.

O site usa a porta 587 (STARTTLS). A porta 465 não funciona.

## 2. Configure

**No servidor:** preencha as linhas `EMAIL_...` do arquivo `.env` e rode `docker compose up -d`.

**No seu computador (para testar):**

```
dotnet user-secrets set "Email:Host" "smtp.gmail.com" --project src/SeuMenu.Web
dotnet user-secrets set "Email:User" "voce@gmail.com" --project src/SeuMenu.Web
dotnet user-secrets set "Email:From" "voce@gmail.com" --project src/SeuMenu.Web
dotnet user-secrets set "Email:Password" "senha de app" --project src/SeuMenu.Web
```

Depois reinicie o site.

## 3. Teste

Entre em **Admin > Cobrança e suporte** e use **Enviar um teste para**.

## Quando os avisos saem

Entre 8h e 20h (horário de Brasília), uma vez cada um por vencimento:

- 5 dias antes de vencer;
- no dia seguinte ao vencimento, se não pagou;
- quando os pedidos são pausados, depois de 7 dias de atraso.

O e-mail de pagamento recebido sai na hora em que você clica em **Recebi**. Vão para todos os acessos da loja que não estão bloqueados.
