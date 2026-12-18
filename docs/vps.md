# Publicando o Menu-D em uma VPS

O servidor roda três peças com Docker: o site, o banco PostgreSQL e o Caddy, que cuida do HTTPS sozinho.

## Antes de começar
- **VPS** com Ubuntu 24.04 e, de preferência, 4 GB de RAM (com menos de 2 GB a montagem do site pode falhar). Um servidor no Brasil deixa o site mais rápido para os clientes.
- **Domínio** `menu-d.com.br` com dois registros DNS do tipo `A` apontando para o IP da VPS: um com o nome em branco e outro com o nome `www`. Se existir um registro `AAAA`, ele precisa apontar para o IPv6 da mesma VPS; senão, apague-o.
- Portas **80** e **443** liberadas no firewall do provedor, além da 22 (SSH).

## 1. Entrar no servidor e instalar o Docker
No seu computador, pelo PowerShell:

```
ssh root@IP_DA_VPS
```

Os próximos comandos são todos dentro do servidor:

```
apt update && apt upgrade -y
apt install -y git curl
curl -fsSL https://get.docker.com | sh
```

## 2. Baixar o projeto

```
git clone https://github.com/persiopg/SeuMenu.git /opt/seumenu
cd /opt/seumenu
```

## 3. Preencher as senhas

```
cp .env.example .env
chmod 600 .env
openssl rand -hex 24
nano .env
```

O `openssl` mostra uma senha aleatória: use-a em `DB_PASSWORD`. O `DOMAIN` já vem preenchido. Preencha também `ADMIN_EMAIL` e `ADMIN_PASSWORD`.
Para salvar no nano: `Ctrl+O`, `Enter`, `Ctrl+X`.

Defina `DB_PASSWORD` e `ADMIN_PASSWORD` com calma: elas valem na primeira subida, e mudar o `.env` depois não troca as senhas já criadas.

## 4. Ligar

```
docker compose up -d --build
docker compose ps
```

A primeira vez demora alguns minutos. Depois abra `https://menu-d.com.br/login` e entre com o e-mail e a senha de administrador.

Se algo der errado, veja as mensagens:

```
docker compose logs --tail 50 web
docker compose logs --tail 50 caddy
```

## 5. Login com Google (carteirinha)
No Google Cloud Console, adicione `https://menu-d.com.br/signin-google` aos redirecionamentos autorizados.
Preencha `GOOGLE_CLIENT_ID` e `GOOGLE_CLIENT_SECRET` no `.env` e rode `docker compose up -d`.

## 6. Backup automático
Teste uma vez:

```
sh deploy/backup.sh
```

Para rodar todo dia às 4h (horário do servidor), abra `crontab -e` e adicione:

```
0 4 * * * cd /opt/seumenu && sh deploy/backup.sh >> /var/log/seumenu-backup.log 2>&1
```

As cópias ficam em `/opt/seumenu/backups` por 14 dias. **Elas estão no mesmo servidor**: baixe uma cópia com frequência. No seu computador:

```
scp -r root@IP_DA_VPS:/opt/seumenu/backups .
```

### Restaurar
**Isto substitui os dados atuais.** Troque `DATA` pela data do arquivo:

```
docker compose stop web
docker compose exec -T db pg_restore -U seumenu -d seumenu --clean --if-exists < backups/banco-DATA.dump
docker compose start web
docker compose exec -T web tar -xz -C /data < backups/fotos-DATA.tar.gz
```

## Atualizar o site
Depois de enviar as mudanças para o GitHub, faça um backup e atualize:

```
cd /opt/seumenu
sh deploy/backup.sh
git pull
docker compose up -d --build
```

O site fica fora do ar por alguns segundos. Banco, fotos e logins são mantidos.

> **Nunca** rode `docker compose down -v`: o `-v` apaga o banco e as fotos.
