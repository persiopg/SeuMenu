# Menu-D

Site: https://menu-d.com.br (no código e no repositório, o projeto mantém o nome interno `SeuMenu`)

Plataforma white-label de cardápio digital: o cliente monta o pedido e ele chega pronto no WhatsApp da loja.

| Área | URL | Quem acessa |
|---|---|---|
| Cardápio público | `/{slug}` (ex.: `/zabala`) | Qualquer pessoa |
| Painel da loja | `/painel` | Lojista (papel `Lojista`) |
| Gestão | `/admin` | Só você (papel `SuperAdmin`) |

## Stack
.NET 11 · Blazor (SSR + Interactive Server) · EF Core 11 + PostgreSQL · ASP.NET Identity

```
src/SeuMenu.Domain          entidades, cálculo de total, mensagem do WhatsApp
src/SeuMenu.Infrastructure  DbContext, migrations, serviços, upload de imagens, seed
src/SeuMenu.Web             páginas Blazor (admin, painel, cardápio), login
tests/SeuMenu.Tests         unitários + integração (banco em memória)
```

## Rodando localmente
1. Tenha um PostgreSQL (local, ou gratuito no Neon/Supabase) e ajuste `ConnectionStrings:Default`
   em `src/SeuMenu.Web/appsettings.json` (ou `dotnet user-secrets`).
2. `dotnet run --project src/SeuMenu.Web` (as migrations são aplicadas sozinhas na subida).
3. Em Development são criados:
   - SuperAdmin: `admin@seumenu.com` / `Admin@12345`
   - Loja demo `/zabala` com o lojista `lojista@zabala.com` / `Zabala@123`

Testes: `dotnet test`

### Carteirinha de fidelidade (login com Google)
O cliente entra em `/carteirinha` com o Google. Para ligar o login de verdade, crie um
"ID do cliente OAuth" (tipo *Aplicativo da Web*) no Google Cloud Console, com o redirecionamento
`https://menu-d.com.br/signin-google` (local: `http://localhost:5054/signin-google`), e guarde:

```
dotnet user-secrets set "Authentication:Google:ClientId" "..." --project src/SeuMenu.Web
dotnet user-secrets set "Authentication:Google:ClientSecret" "..." --project src/SeuMenu.Web
```

Sem isso, em Development o botão "Entrar com Google" entra como **Cliente Teste** (para testar);
em produção o login fica indisponível.

Nova migration: `dotnet ef migrations add Nome -p src/SeuMenu.Infrastructure -s src/SeuMenu.Web -o Data/Migrations`

## Publicando em uma VPS
Passo a passo em [docs/vps.md](docs/vps.md) (Docker Compose: site + PostgreSQL + HTTPS automático).

## Regras importantes
- Preços e estoque **sempre** recalculados no servidor; o navegador só manda IDs e quantidades.
- O pedido desconta estoque na hora; cancelar no painel devolve.
- Nome, slug, logo, cores e plano só o SuperAdmin altera.
- Planos (preços e limites) ficam em `src/SeuMenu.Domain/Plans.cs`. O limite de produtos conta só os visíveis; mesa e fidelidade são travadas no servidor.
- Mensalidade: paga por Pix na conta do Menu-D e confirmada à mão em `/admin/lojistas` (botão Recebi). Com mais de 7 dias de atraso a loja para de receber pedidos; loja sem vencimento nunca é pausada. Regras em `src/SeuMenu.Domain/Billing.cs`, e-mails em [docs/email.md](docs/email.md).
- Imagens enviadas são otimizadas no servidor (SkiaSharp): viram WebP, sem metadados, com no máximo 512px (logo) ou 1200px (produto). Limites em `Storage` no appsettings.
- Carteirinha: o selo entra só quando o pedido é **concluído**; cancelar um pedido com prêmio devolve os selos.
  Para parar o programa, a loja marca um encerramento com prazo: ele vale até a data e quem tem selos é avisado na carteirinha (o cardápio mostra só a data e o atalho para ela).
  A loja não vê dados do cliente (só o primeiro nome). O cliente pode excluir a conta em `/carteirinha` (LGPD).
- A Política de Privacidade (`/privacidade`) é um **rascunho**: revisar com advogado antes de publicar.
- Em produção, defina `SuperAdmin:Email`/`SuperAdmin:Password` por variável de ambiente/secret.
