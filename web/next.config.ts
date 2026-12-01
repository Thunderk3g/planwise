import type { NextConfig } from "next";

// Every page renders per request so the proxy can give it a CSP nonce
// (architecture.md 3.4). Partial Prerendering and cacheComponents are therefore off.
const nextConfig: NextConfig = {
  output: "standalone",
  poweredByHeader: false,
  reactStrictMode: true,
  productionBrowserSourceMaps: false,
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
};

export default nextConfig;
