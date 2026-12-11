from app.routers import (
    admin,
    auth,
    collab,
    health,
    issues,
    notifications,
    planning,
    portal,
    projects,
    reports,
    search,
    service_desk,
)

ROUTERS = (
    health.router,
    auth.router,
    projects.router,
    issues.router,
    collab.router,
    search.router,
    notifications.router,
    reports.router,
    planning.router,
    service_desk.router,
    portal.router,
    admin.router,
)
