# Menu-D

Site: https://menu-d.com.br (no código, os projetos usam `MenuD`, já que C# não aceita hífen em nomes)

Plataforma white-label de cardápio digital: o cliente monta o pedido e ele chega direto no painel da loja (som, aviso e impressão automática).

| Área | URL | Quem acessa |
|---|---|---|
| Cardápio público | `/{slug}` (ex.: `/zabala`) | Qualquer pessoa |
| Painel da loja | `/painel` | Lojista (papel `Lojista`) |
| Gestão | `/admin` | Só você (papel `SuperAdmin`) |

## Stack
.NET 11 · Blazor (SSR + Interactive Server) · EF Core 11 + PostgreSQL · ASP.NET Identity

```
src/MenuD.Domain          entidades, cálculo de total, mensagem do WhatsApp
src/MenuD.Infrastructure  DbContext, migrations, serviços, upload de imagens, seed
src/MenuD.Web             páginas Blazor (admin, painel, cardápio), login
tests/MenuD.Tests         unitários + integração (banco em memória)
```

## Rodando localmente
1. Tenha um PostgreSQL (local, ou gratuito no Neon/Supabase) e ajuste `ConnectionStrings:Default`
   em `src/MenuD.Web/appsettings.json` (ou `dotnet user-secrets`).
2. `dotnet run --project src/MenuD.Web` (as migrations são aplicadas sozinhas na subida).
3. Em Development são criados:
   - SuperAdmin: `admin@menu-d.com.br` / `Admin@12345`
   - Loja demo `/zabala` com o lojista `lojista@zabala.com` / `Zabala@123`

Testes: `dotnet test`

### Carteirinha de fidelidade (login com Google)
O cliente entra em `/perfil` com o Google (o antigo `/carteirinha` redireciona para lá, por causa dos QR codes já impressos). Para ligar o login de verdade, crie um
"ID do cliente OAuth" (tipo *Aplicativo da Web*) no Google Cloud Console, com o redirecionamento
`https://menu-d.com.br/signin-google` (local: `http://localhost:5054/signin-google`), e guarde:

```
dotnet user-secrets set "Authentication:Google:ClientId" "..." --project src/MenuD.Web
dotnet user-secrets set "Authentication:Google:ClientSecret" "..." --project src/MenuD.Web
```

Sem isso, em Development o botão "Entrar com Google" entra como **Cliente Teste** (para testar);
em produção o login fica indisponível.

Nova migration: `dotnet ef migrations add Nome -p src/MenuD.Infrastructure -s src/MenuD.Web -o Data/Migrations`

## Publicando em uma VPS
Passo a passo em [docs/vps.md](docs/vps.md) (Docker Compose: site + PostgreSQL + HTTPS automático).

## Regras importantes
- Preços e estoque **sempre** recalculados no servidor; o navegador só manda IDs e quantidades.
- O pedido desconta estoque na hora; cancelar no painel devolve.
- O lojista muda nome, logo e cor em `/painel/aparencia`. Slug e plano só o SuperAdmin altera. Com cor clara, o texto escurece sozinho (`src/MenuD.Domain/BrandColors.cs`).
- Planos (preços e limites) ficam em `src/MenuD.Domain/Plans.cs`. O limite de produtos conta só os visíveis; os acessos da equipe são travados no servidor. Mesas e contas das mesas estão em todos os planos.
- Mensalidade: depois do teste, no cartão de crédito (mensal ou anual, cobrança e confirmação automáticas pelo Mercado Pago, veja [docs/mercado-pago.md](docs/mercado-pago.md)) ou, só no anual, por Pix confirmado à mão em `/admin/lojistas` (botão Recebi). Sem o Mercado Pago configurado, tudo fica no Pix manual. Com mais de 7 dias de atraso a loja para de receber pedidos; loja sem vencimento nunca é pausada. Regras em `src/MenuD.Domain/Billing.cs`, e-mails em [docs/email.md](docs/email.md).
- Imagens enviadas são otimizadas no servidor (SkiaSharp): viram WebP, sem metadados, com no máximo 512px (logo) ou 1200px (produto). Limites em `Storage` no appsettings.
- Contas das mesas (`/painel/contas`): juntam os pedidos de mesa ainda não pagos (`Order.PaidAt` nulo), mesmo os já concluídos. Fechar marca os pedidos escolhidos como pagos e concluídos; voltar o status de um deles reabre a conta. Os 10% de serviço são só para a cobrança: não entram no total do pedido nem nos relatórios.
- Plano Completo (`PlanInfo.Growth`, regras em `GrowthService` e `SalesDetails`): **Trazer de volta** (`/painel/clientes/voltar`) lista quem parou de pedir e soma os pedidos feitos até 30 dias depois de a loja chamar; **Peça também** sugere na sacola até 3 produtos de outra categoria, pelos pedidos dos últimos 90 dias (loja sem pedidos não mostra nada); **análise de vendas** em Relatórios, com planilha em `/painel/relatorios/pedidos.csv`. O texto dos cartões fica em `Plans.cs` (`Highlights`).
- Equipe (`/painel/equipe`): papéis `Garcom` (contas e novo pedido) e `Cozinha` (só `/painel/cozinha`, sem preços nem dados do cliente). O limite por plano é `MaxStaff`. A equipe não recebe e-mail de cobrança.
- Cozinha terminou (`Order.KitchenDoneAt`): mesa e retirada passam para "Pronto"; na entrega o status não muda, porque "Pronto" aparece para o cliente como "Saiu para entrega".
- Pix do pedido: com "Cobrar o Pix pelo pedido" ligado, o cliente recebe o copia e cola com o valor certo (`PixCode.ForOrder`) ao enviar e no acompanhamento. É Pix comum na chave da loja: ninguém confirma sozinho, a loja confere no banco e clica em **Pix recebido**.
- Carteirinha: disponível em todos os planos. O selo entra só quando o pedido é **concluído**; cancelar um pedido com prêmio devolve os selos.
  Para parar o programa, a loja marca um encerramento com prazo: ele vale até a data e quem tem selos é avisado na carteirinha (o cardápio mostra só a data e o atalho para ela).
  A loja não vê dados do cliente (só o primeiro nome). No perfil o cliente vê os pedidos feitos com a conta, as carteirinhas e "Meus dados" (`/perfil/dados`: telefone e endereços), e pode excluir a conta (LGPD).
- A Política de Privacidade (`/privacidade`) é um **rascunho**: revisar com advogado antes de publicar.
- Cadastro pelo site (`/cadastro`): cria a loja e o login do lojista, com `Billing.TrialDays` (14) dias até o primeiro vencimento. O admin recebe e-mail se o e-mail estiver configurado.
- Horário automático: a loja só recebe pedidos online dentro dos horários (Brasília) **e** com a chave "Recebendo pedidos" ligada. Fechar depois da meia-noite vale (18:00 às 02:00). O balcão ignora o horário.
- Taxa por bairro: com bairros cadastrados, o cliente escolhe numa lista e só há entrega nos bairros da lista (compara sem acento e entende abreviação: "Jd." = "Jardim", em `Neighborhoods.Key`). Sem bairros, vale a taxa única.
- Escolher bairros: a loja escolhe a cidade uma vez (lista do IBGE em `cidades.txt`) e os bairros vêm do ViaCEP (`CepService.ListNeighborhoodsAsync`), com os mesmos nomes que o CEP do cliente preenche. Em cidade grande pode faltar algum: dá para buscar pelo CEP ou digitar.
- Histórico do cliente (`/painel/clientes` e Novo pedido): reconhecido pelo telefone (`Order.PhoneKey`), só dentro da própria loja e só no painel, nunca no cardápio público. A regra do "de sempre" está em `src/MenuD.Domain/CustomerHabits.cs`.
- Mensagens prontas (`/painel/clientes`, botão Mensagem): os textos estão em `src/MenuD.Domain/CustomerMessages.cs`. Abrem no WhatsApp da loja e o envio é sempre manual. Só aparecem os cupons que aquele cliente ainda pode usar.
- Tamanhos: com tamanhos, o cliente escolhe um e vale o preço dele. Meio a meio: ligado por categoria, cobra o mais caro ou a média; o segundo sabor precisa ter o mesmo tamanho. O estoque desconta só do primeiro sabor.
- Cupons: porcentagem ou valor (sobre os produtos) ou entrega grátis; mínimo, validade, limite de usos e "1 por telefone". Cancelar o pedido devolve o uso.
- Status do pedido: Recebido → Em preparo → Pronto (saiu para entrega / pronto para retirar) → Concluído. O cliente acompanha em `/{slug}/pedido/{id}` (link vai na mensagem do WhatsApp).
- Painel: aviso sonoro de pedido novo em qualquer tela (o navegador só toca som depois de um clique na página), comanda para impressora de 80 mm em `/painel/pedidos/{id}/imprimir` e relatórios em `/painel/relatorios`.
- Avisos no celular (Pedidos → "Avisos no celular"): Web Push sem biblioteca (`WebPushCrypto`, `PushService`, `wwwroot/sw.js`). As chaves VAPID são criadas sozinhas no primeiro uso e ficam em `PlatformSettings`. Só pedidos do cardápio avisam (o balcão não). Precisa de https (no PC, localhost também vale); no iPhone, só com o painel adicionado à Tela de Início.
- Relatórios: o "Comparativo das mesas" mostra pedidos, valor vendido e ticket médio de cada mesa no período.
- Em produção, defina `SuperAdmin:Email`/`SuperAdmin:Password` por variável de ambiente/secret.
