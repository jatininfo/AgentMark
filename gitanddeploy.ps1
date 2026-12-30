git fetch
git pull
docker build -t agentmark/trading-agent:local -f Dockerfile . 
docker build -t agentmark/dashboard:local -f web/Dockerfile ./web
docker compose up -d --build --force-recreate --remove-orphans postgres redis trading-agent dashboard
