#!/bin/sh
set -e

echo "=== CarInterior API Starting ==="
echo "Waiting for PostgreSQL database to become ready..."

until pg_isready -h db -p 5432 -U carinterior_app -d carinterior; do
  echo "PostgreSQL is not ready yet - sleeping 2s..."
  sleep 2
done

echo "PostgreSQL is ready! Running EF Core migrations..."
dotnet CarInterior.Api.dll migrate

echo "Syncing catalog products and sellers..."
dotnet CarInterior.Api.dll import-catalog || true

echo "Starting CarInterior API web host..."
exec dotnet CarInterior.Api.dll
