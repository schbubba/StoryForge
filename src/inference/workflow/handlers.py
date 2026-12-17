"""The workflow step handler registry.

Every handler receives the resolved step request and a context of services.
A handler returns a WorkflowStepResult and never raises a provider error at the
caller; the service turns an expected failure into ``failed``.

Handler areas live in their own modules. This file only holds the registry.
"""

from __future__ import annotations

from .contracts import WorkflowStepRequest, WorkflowStepResult
from .data_handlers import data_collect, data_merge, data_select, foreach_apply
from .evaluation_handlers import evaluate
from .media_handlers import media_generate
from .packaging_handlers import bundle_package, export_package, svg_sanitize
from .step_support import StepContext
from .text_handlers import (
    foreach_generate,
    plan_generate,
    template_render,
    text_generate,
    text_review,
    text_validate,
)
from .timeline_handlers import timeline_build
from .timeline_render_handlers import timeline_render


async def human_approval(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """The host owns the pause; this keeps the runtime contract complete."""
    return WorkflowStepResult(status="waiting_for_approval")


HANDLERS = {
    "text.generate@1.0.0": text_generate,
    "plan.generate@1.0.0": plan_generate,
    "text.review@1.0.0": text_review,
    "text.review@1.1.0": text_review,
    "text.validate@1.0.0": text_validate,
    "template.render@1.0.0": template_render,
    "foreach.apply@1.0.0": foreach_apply,
    "foreach.generate@1.1.0": foreach_generate,
    "data.select@1.0.0": data_select,
    "data.collect@1.0.0": data_collect,
    "data.merge@1.0.0": data_merge,
    "evaluate@1.0.0": evaluate,
    "media.generate@1.0.0": media_generate,
    "timeline.build@1.0.0": timeline_build,
    "timeline.render@1.0.0": timeline_render,
    "svg.sanitize@1.0.0": svg_sanitize,
    "export.package@1.0.0": export_package,
    "bundle.package@1.0.0": bundle_package,
    "human.approval@1.0.0": human_approval,
}


__all__ = ["HANDLERS", "StepContext"]
