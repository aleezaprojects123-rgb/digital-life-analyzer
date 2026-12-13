"""the extension's Start/Stop lock: tracking_devices, tracking_codes

Revision ID: 0003
Revises: 0002
Create Date: 2026-12-13
"""
from alembic import op
import sqlalchemy as sa

revision = "0003"
down_revision = "0002"
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.create_table(
        "tracking_devices",
        sa.Column("id", sa.Uuid(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("user_id", sa.Uuid(), nullable=False),
        sa.Column("install_id", sa.Uuid(), nullable=False),
        sa.Column("token_hash", sa.String(length=64), nullable=True),
        sa.Column("token_version", sa.Integer(), nullable=False),
        sa.Column("state", sa.String(length=3), server_default="on", nullable=False),
        sa.Column("state_changed_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
        sa.Column("created_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
        sa.CheckConstraint("state IN ('on', 'off')", name=op.f("ck_tracking_devices_state_known")),
        sa.ForeignKeyConstraint(
            ["user_id"], ["users.id"], name=op.f("fk_tracking_devices_user_id_users"), ondelete="CASCADE"
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_tracking_devices")),
        sa.UniqueConstraint("user_id", "install_id", name=op.f("uq_tracking_devices_user_id")),
        sa.UniqueConstraint("token_hash", name=op.f("uq_tracking_devices_token_hash")),
    )
    op.create_index(op.f("ix_tracking_devices_user_id"), "tracking_devices", ["user_id"])
    op.create_table(
        "tracking_codes",
        sa.Column("id", sa.Uuid(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("device_id", sa.Uuid(), nullable=False),
        sa.Column("action", sa.String(length=8), nullable=False),
        sa.Column("code_hash", sa.String(length=64), nullable=False),
        sa.Column("created_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
        sa.Column("expires_at", sa.DateTime(timezone=True), nullable=False),
        sa.Column("attempts", sa.Integer(), server_default="0", nullable=False),
        sa.Column("used_at", sa.DateTime(timezone=True), nullable=True),
        sa.CheckConstraint("action IN ('start', 'stop', 'sign_out')", name=op.f("ck_tracking_codes_action_known")),
        sa.ForeignKeyConstraint(
            ["device_id"],
            ["tracking_devices.id"],
            name=op.f("fk_tracking_codes_device_id_tracking_devices"),
            ondelete="CASCADE",
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_tracking_codes")),
    )
    op.create_index(op.f("ix_tracking_codes_device_id"), "tracking_codes", ["device_id"])


def downgrade() -> None:
    op.drop_table("tracking_codes")
    op.drop_table("tracking_devices")
