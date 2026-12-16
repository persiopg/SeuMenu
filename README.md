# SeuMenu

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

Nova migration: `dotnet ef migrations add Nome -p src/SeuMenu.Infrastructure -s src/SeuMenu.Web -o Data/Migrations`

## Regras importantes
- Preços e estoque **sempre** recalculados no servidor; o navegador só manda IDs e quantidades.
- O pedido desconta estoque na hora; cancelar no painel devolve.
- Nome, slug, logo e cores só o SuperAdmin altera.
- Imagens enviadas são otimizadas no servidor (SkiaSharp): viram WebP, sem metadados, com no máximo 512px (logo) ou 1200px (produto). Limites em `Storage` no appsettings.
- Em produção, defina `SuperAdmin:Email`/`SuperAdmin:Password` por variável de ambiente/secret.
