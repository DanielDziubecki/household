import { database, defineRailway, empty, github, project, service } from "railway/iac";

const region = "europe-west4-drams3a"; // EU West (Amsterdam)

export default defineRailway(() => {
  const postgres = database("postgres", "postgres", {
    image: "postgres:17-alpine",
    defaultMountPath: "/var/lib/postgresql/data",
    region,
    volume: { region },
  });
  // Railway creates a database with a public proxy on this port; null removes it, an empty map would keep it.
  postgres.networking = { serviceDomains: {}, customDomains: {}, tcpProxies: { "5432": null } };

  const provisionOnly = process.env.HOUSEHOLD_RAILWAY_PROVISION_ONLY === "1";
  // Bootstrap needs an app domain before Google issues credentials; don't deploy the empty shell.
  const app = provisionOnly ? service("app", { source: empty() }) : service("app", {
    source: github("DanielDziubecki/household", { branch: "main" }),
    build: { builder: "DOCKERFILE", dockerfilePath: "src/Household.Web/Dockerfile" },
    preDeploy: "dotnet Household.Web.dll --migrate",
    healthcheck: "/health",
    healthcheckTimeout: 120,
    regions: { [region]: 1 },
    env: {
      ASPNETCORE_URLS: "http://0.0.0.0:8080",
      PORT: "8080",
      Database__MigrateOnStartup: "false",
      Hosting__BehindHttpsProxy: "true",
      AllowedHosts: "${{RAILWAY_PUBLIC_DOMAIN}};healthcheck.railway.app",
      ConnectionStrings__Household:
        `Host=${postgres.env.RAILWAY_PRIVATE_DOMAIN};Port=${postgres.env.PGPORT};Database=${postgres.env.PGDATABASE};` +
        `Username=${postgres.env.PGUSER};Password=${postgres.env.PGPASSWORD}`,
    },
  });

  return project("household", {
    environments: ["production"],
    variables: { managed: true, ignore: ["RAILWAY_*", "app/Authentication__*", "app/OpenRouter__*"] },
    resources: [postgres, app],
  });
});
