from app.routers import (
    admin,
    auth,
    calendar,
    collab,
    health,
    issues,
    meetings,
    notifications,
    planning,
    projects,
    reports,
    search,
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
    admin.router,
    meetings.router,
    calendar.router,
)
