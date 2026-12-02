from app.routers import admin, auth, health, issues, projects

ROUTERS = (health.router, auth.router, projects.router, issues.router, admin.router)
