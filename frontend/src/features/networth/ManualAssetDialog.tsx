import { zodResolver } from '@hookform/resolvers/zod'
import { useEffect } from 'react'
import { useForm } from 'react-hook-form'
import { Button, Form, FormControl, FormLabel, Modal } from 'react-bootstrap'
import { useTranslation } from 'react-i18next'
import { z } from 'zod'

import { useAuth } from '@/features/auth/useAuth'
import { amountValueAs } from '@/lib/amount'
import { toDateInputValue } from '@/lib/calendarDate'
import { useNotificationContext } from '@/shell/toast/useNotificationContext'

import {
  ASSET_CATEGORIES,
  LIABILITY_CATEGORIES,
  useSaveManualAssetMutation,
  type ManualAsset,
  type ManualAssetCategory,
  type ManualAssetKind,
} from './manualAssetsApi'

const KINDS: ManualAssetKind[] = ['Asset', 'Liability']

// Client-side mirror of SaveManualAssetValidator; the API stays the authoritative check.
const manualAssetSchema = z.object({
  name: z.string().trim().min(1, 'common:validation.nameRequired').max(128, 'common:validation.nameTooLong'),
  kind: z.enum(['Asset', 'Liability']),
  category: z.string().min(1),
  value: z
    .number({ message: 'networth:manual.validation.valueRequired' })
    .min(0, 'networth:manual.validation.valueRequired'),
  valuedAt: z.string(),
  notes: z.string().max(512, 'networth:manual.validation.notesTooLong'),
})

type ManualAssetFormInput = z.input<typeof manualAssetSchema>
type ManualAssetFormValues = z.output<typeof manualAssetSchema>

function categoriesFor(kind: ManualAssetKind): ManualAssetCategory[] {
  return kind === 'Asset' ? ASSET_CATEGORIES : LIABILITY_CATEGORIES
}

/** Today's date in the browser's time zone, as YYYY-MM-DD. */
function today(): string {
  const now = new Date()
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`
}

export interface ManualAssetDialogProps {
  show: boolean
  onHide: () => void
  editTarget: ManualAsset | null
  /** Kind preselected for a new entry. */
  initialKind: ManualAssetKind
}

/** Create/edit form for one manual asset or liability. */
export function ManualAssetDialog({ show, onHide, editTarget, initialKind }: ManualAssetDialogProps) {
  const { t } = useTranslation(['networth', 'common'])
  const { accessToken } = useAuth()
  const { showNotification } = useNotificationContext()
  const saveMutation = useSaveManualAssetMutation()

  const form = useForm<ManualAssetFormInput, unknown, ManualAssetFormValues>({
    resolver: zodResolver(manualAssetSchema),
    defaultValues: { name: '', kind: initialKind, category: categoriesFor(initialKind)[0], value: 0, valuedAt: today(), notes: '' },
  })

  useEffect(() => {
    if (!show) return
    if (editTarget) {
      form.reset({
        name: editTarget.name,
        kind: editTarget.kind,
        category: editTarget.category,
        value: editTarget.value,
        valuedAt: toDateInputValue(editTarget.valuedAt),
        notes: editTarget.notes ?? '',
      })
    } else {
      form.reset({
        name: '',
        kind: initialKind,
        category: categoriesFor(initialKind)[0],
        value: 0,
        valuedAt: today(),
        notes: '',
      })
    }
  }, [show, editTarget, initialKind, form])

  const kind = form.watch('kind') as ManualAssetKind
  const categories = categoriesFor(kind)

  // Keep the category valid when the kind changes (a car is not a liability category).
  useEffect(() => {
    const allowed = categoriesFor(kind)
    const current = form.getValues('category') as ManualAssetCategory
    if (!allowed.includes(current)) form.setValue('category', allowed[0])
  }, [kind, form])

  async function onSubmit(values: ManualAssetFormValues) {
    try {
      await saveMutation.mutateAsync({
        accessToken: accessToken ?? '',
        id: editTarget?.id ?? null,
        body: {
          name: values.name,
          kind: values.kind,
          category: values.category as ManualAssetCategory,
          value: values.value,
          valuedAt: values.valuedAt || null,
          notes: values.notes.trim() || null,
        },
      })
      showNotification({ message: t(editTarget ? 'networth:manual.toasts.updated' : 'networth:manual.toasts.created'), variant: 'success' })
      onHide()
    } catch {
      showNotification({ message: t('networth:manual.saveError'), variant: 'danger' })
    }
  }

  const errors = form.formState.errors

  return (
    <Modal show={show} onHide={onHide} centered>
      <Modal.Header closeButton>
        <Modal.Title>{t(editTarget ? 'networth:manual.dialog.editTitle' : 'networth:manual.dialog.newTitle')}</Modal.Title>
      </Modal.Header>

      <Form onSubmit={form.handleSubmit(onSubmit)} noValidate>
        <Modal.Body>
          <div className="mb-3">
            <FormLabel htmlFor="manual-asset-kind">{t('networth:manual.dialog.kindLabel')}</FormLabel>
            <Form.Select id="manual-asset-kind" {...form.register('kind')}>
              {KINDS.map((option) => (
                <option key={option} value={option}>
                  {t(`networth:manual.kinds.${option}`)}
                </option>
              ))}
            </Form.Select>
          </div>

          <div className="mb-3">
            <FormLabel htmlFor="manual-asset-name">{t('networth:manual.dialog.nameLabel')}</FormLabel>
            <FormControl
              id="manual-asset-name"
              autoFocus
              placeholder={t(kind === 'Asset' ? 'networth:manual.dialog.assetPlaceholder' : 'networth:manual.dialog.liabilityPlaceholder')}
              isInvalid={!!errors.name}
              {...form.register('name')}
            />
            {errors.name && <div className="text-danger fs-xs mt-1">{t(errors.name.message ?? '')}</div>}
          </div>

          <div className="mb-3">
            <FormLabel htmlFor="manual-asset-category">{t('networth:manual.dialog.categoryLabel')}</FormLabel>
            <Form.Select id="manual-asset-category" {...form.register('category')}>
              {categories.map((option) => (
                <option key={option} value={option}>
                  {t(`networth:manual.categories.${option}`)}
                </option>
              ))}
            </Form.Select>
          </div>

          <div className="mb-3">
            <FormLabel htmlFor="manual-asset-value">
              {t(kind === 'Asset' ? 'networth:manual.dialog.assetValueLabel' : 'networth:manual.dialog.liabilityValueLabel')}
            </FormLabel>
            <FormControl
              id="manual-asset-value"
              type="text"
              inputMode="decimal"
              autoComplete="off"
              isInvalid={!!errors.value}
              {...form.register('value', { setValueAs: amountValueAs })}
            />
            {errors.value && <div className="text-danger fs-xs mt-1">{t(errors.value.message ?? '')}</div>}
          </div>

          <div className="mb-3">
            <FormLabel htmlFor="manual-asset-valued-at">{t('networth:manual.dialog.valuedAtLabel')}</FormLabel>
            <FormControl id="manual-asset-valued-at" type="date" max={today()} {...form.register('valuedAt')} />
          </div>

          <div className="mb-2">
            <FormLabel htmlFor="manual-asset-notes">{t('networth:manual.dialog.notesLabel')}</FormLabel>
            <FormControl id="manual-asset-notes" as="textarea" rows={2} isInvalid={!!errors.notes} {...form.register('notes')} />
            {errors.notes && <div className="text-danger fs-xs mt-1">{t(errors.notes.message ?? '')}</div>}
          </div>
        </Modal.Body>

        <Modal.Footer>
          <Button variant="light" type="button" onClick={onHide}>
            {t('common:actions.cancel')}
          </Button>
          <Button variant="primary" type="submit" disabled={saveMutation.isPending}>
            {t('common:actions.save')}
          </Button>
        </Modal.Footer>
      </Form>
    </Modal>
  )
}
