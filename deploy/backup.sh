#!/bin/sh
# Salva o banco e as fotos em backups/ e apaga cópias com mais de 14 dias.
set -eu
umask 077
cd "$(dirname "$0")/.."
mkdir -p backups
now=$(date +%Y%m%d-%H%M%S)

# Grava em .tmp e renomeia no fim: um backup que falhou não parece completo.
docker compose exec -T db pg_dump -U seumenu -Fc seumenu > "backups/banco-$now.tmp"
mv "backups/banco-$now.tmp" "backups/banco-$now.dump"
docker compose exec -T web tar -cz -C /data uploads > "backups/fotos-$now.tmp"
mv "backups/fotos-$now.tmp" "backups/fotos-$now.tar.gz"

find backups -type f -mtime +14 -delete
echo "Backup $now concluído."
