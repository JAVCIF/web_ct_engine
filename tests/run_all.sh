#!/usr/bin/env bash
# Corre todas las pruebas sin interfaz: núcleo y agente JS (Chrome), Ren'Py (Python) y RGSS (Ruby).
# Uso (desde cualquier carpeta):  tests/run_all.sh        Requisitos: .NET 10, Chrome/Chromium, Python 3, Ruby
set -u
cd "$(dirname "$0")/.."
CHROME="${CHROME:-$(command -v google-chrome || command -v google-chrome-stable || command -v chromium || command -v chromium-browser)}"
fails=0
PIDS=()
cleanup() { for p in "${PIDS[@]:-}"; do kill "$p" 2>/dev/null; done; }
trap cleanup EXIT

dotnet build tests/CoreSmoke -c Release -v q -nologo && \
dotnet build tests/AgentSmoke -c Release -v q -nologo && \
dotnet build tests/RgssSmoke -c Release -v q -nologo || exit 1

run() {
  local name="$1"; shift
  echo "===== $name"
  if "$@"; then echo "----- $name: OK"; else echo "----- $name: FALLA"; fails=$((fails + 1)); fi
}

start_chrome() {   # puerto página
  "$CHROME" --headless=new --no-sandbox --disable-gpu --allow-file-access-from-files \
    --remote-debugging-port="$1" --user-data-dir="$(mktemp -d)" "file://$PWD/tests/mock/$2" >/dev/null 2>&1 &
  PIDS+=($!)
  for _ in $(seq 1 40); do curl -s "http://127.0.0.1:$1/json/version" >/dev/null && return 0; sleep 0.25; done
  echo "Chrome no abrió el puerto $1"; return 1
}

start_chrome 9333 rpgmaker-mock.html && run "Núcleo (CoreSmoke)" dotnet run --project tests/CoreSmoke -c Release --no-build -- 9333
start_chrome 9334 agent-mock.html && run "Agente JS (AgentSmoke)" dotnet run --project tests/AgentSmoke -c Release --no-build -- 9334
run "Puente Ren'Py" python3 tests/renpy/test_bridge.py 9394
run "Puente RGSS (RgssSmoke)" dotnet run --project tests/RgssSmoke -c Release --no-build

echo
[ "$fails" -eq 0 ] && echo "TODAS LAS PRUEBAS OK" || echo "$fails PRUEBA(S) CON FALLAS"
exit "$fails"
