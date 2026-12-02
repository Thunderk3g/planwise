from app.routers import admin, auth, collab, health, issues, notifications, projects, search

ROUTERS = (
    health.router,
    auth.router,
    projects.router,
    issues.router,
    collab.router,
    search.router,
    notifications.router,
    admin.router,
)
