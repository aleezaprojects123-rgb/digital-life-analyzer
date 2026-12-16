"""one Start/Stop switch per account: tracking_switches, replacing the per-installation state

Revision ID: 0004
Revises: 0003
Create Date: 2026-12-16
"""
from alembic import op
import sqlalchemy as sa

revision = "0004"
down_revision = "0003"
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.create_table(
        "tracking_switches",
        sa.Column("user_id", sa.Uuid(), nullable=False),
        sa.Column("state", sa.String(length=3), server_default="on", nullable=False),
        sa.Column("changed_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
        sa.CheckConstraint("state IN ('on', 'off')", name=op.f("ck_tracking_switches_state_known")),
        sa.ForeignKeyConstraint(
            ["user_id"], ["users.id"], name=op.f("fk_tracking_switches_user_id_users"), ondelete="CASCADE"
        ),
        sa.PrimaryKeyConstraint("user_id", name=op.f("pk_tracking_switches")),
    )
    # The account takes the state of the installation that was switched most recently.
    op.execute(
        "INSERT INTO tracking_switches (user_id, state, changed_at) "
        "SELECT DISTINCT ON (user_id) user_id, state, state_changed_at FROM tracking_devices "
        "ORDER BY user_id, state_changed_at DESC"
    )
    op.drop_constraint(op.f("ck_tracking_devices_state_known"), "tracking_devices", type_="check")
    op.drop_column("tracking_devices", "state")
    op.drop_column("tracking_devices", "state_changed_at")


def downgrade() -> None:
    op.add_column("tracking_devices", sa.Column("state", sa.String(length=3), server_default="on", nullable=False))
    op.add_column(
        "tracking_devices",
        sa.Column("state_changed_at", sa.DateTime(timezone=True), server_default=sa.func.now(), nullable=False),
    )
    op.create_check_constraint(
        op.f("ck_tracking_devices_state_known"), "tracking_devices", "state IN ('on', 'off')"
    )
    op.execute(
        "UPDATE tracking_devices d SET state = s.state, state_changed_at = s.changed_at "
        "FROM tracking_switches s WHERE s.user_id = d.user_id"
    )
    op.drop_table("tracking_switches")
