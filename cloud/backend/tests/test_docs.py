"""The DOCS_ENABLED switch: the documentation pages can be turned off and nothing else changes."""

import pytest
from fastapi.testclient import TestClient

from app.config import Settings
from app.main import create_app
from tests.conftest import TEST_JWT_SECRET, build_client
from tests.test_accounts import API, PASSWORD, bearer, register

DOC_PAGES = ["/docs", "/redoc", "/openapi.json"]
EMAIL = "ali@example.com"  # made up


@pytest.fixture(autouse=True)
def no_docs_setting(monkeypatch):
    """The same answer on every PC, whatever its environment or .env says."""
    monkeypatch.delenv("DOCS_ENABLED", raising=False)
    use(monkeypatch)


def use(monkeypatch, **values):
    monkeypatch.setattr("app.main.get_settings", lambda: Settings(_env_file=None, **values))


@pytest.mark.parametrize("path", DOC_PAGES)
def test_the_docs_are_on_by_default(path):
    assert TestClient(create_app()).get(path).status_code == 200


@pytest.mark.parametrize("path", [*DOC_PAGES, "/docs/oauth2-redirect"])
def test_switched_off_the_docs_are_not_found(monkeypatch, path):
    use(monkeypatch, docs_enabled=False)
    assert TestClient(create_app()).get(path).status_code == 404


def test_switched_off_the_api_still_works(monkeypatch, app_db):
    use(monkeypatch, docs_enabled=False)
    monkeypatch.setattr("app.routes.health.get_engine", lambda: app_db)
    client = build_client(app_db, TEST_JWT_SECRET)

    assert client.get(f"{API}/health/db").json() == {"database": "ok"}
    assert register(client, EMAIL).status_code == 201
    login = client.post(f"{API}/auth/login", json={"email": EMAIL, "password": PASSWORD})
    assert login.status_code == 200
    signed_in = client.post(
        f"{API}/tracking/sign-in",
        json={"email": EMAIL, "password": PASSWORD, "install_id": "11111111-1111-4111-8111-111111111111"},
    )
    assert signed_in.status_code == 200
    state = client.get(f"{API}/tracking/state", headers=bearer(signed_in.json()["device_token"]))
    assert state.status_code == 200 and state.json()["state"] == "on"


@pytest.mark.parametrize("value", ["", "   "])
def test_an_empty_value_keeps_the_docs_on(monkeypatch, value):
    monkeypatch.setenv("DOCS_ENABLED", value)
    assert Settings(_env_file=None).docs_enabled is True


def test_the_environment_variable_switches_them_off(monkeypatch):
    assert Settings(_env_file=None).docs_enabled is True  # unset
    monkeypatch.setenv("DOCS_ENABLED", "false")
    assert Settings(_env_file=None).docs_enabled is False
