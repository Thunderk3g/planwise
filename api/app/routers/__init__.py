from app.routers import admin, auth, health, projects

ROUTERS = (health.router, auth.router, projects.router, admin.router)
