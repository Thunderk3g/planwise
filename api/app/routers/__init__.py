from app.routers import admin, auth, collab, health, issues, projects

ROUTERS = (
    health.router,
    auth.router,
    projects.router,
    issues.router,
    collab.router,
    admin.router,
)
