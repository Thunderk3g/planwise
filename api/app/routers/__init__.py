from app.routers import admin, auth, collab, health, issues, projects, search

ROUTERS = (
    health.router,
    auth.router,
    projects.router,
    issues.router,
    collab.router,
    search.router,
    admin.router,
)
