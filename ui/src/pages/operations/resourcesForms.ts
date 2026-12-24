import { useState, type FormEvent } from 'react';
import {
  operationsApi,
  type ResourceException,
  type ResourceType,
  type ResourceTypeWriteRequest,
} from '../../api/operationsApi';
import { errorText, parseJsonArray } from './resourcesHelpers';

export interface ResourceTypeFormState {
  typeKey: string;
  setTypeKey: (value: string) => void;
  typeName: string;
  setTypeName: (value: string) => void;
  typeShape: string;
  setTypeShape: (value: string) => void;
  typeMaxCapacity: string;
  setTypeMaxCapacity: (value: string) => void;
  typeDefaultCapacity: string;
  setTypeDefaultCapacity: (value: string) => void;
  typeSameOp: boolean;
  setTypeSameOp: (value: boolean) => void;
  typeBusy: boolean;
  typeError: string | null;
  typeNotice: string | null;
  saveResourceType: (event: FormEvent) => Promise<void>;
}

export function useResourceTypeForm(reload: () => void): ResourceTypeFormState {
  const [typeKey, setTypeKey] = useState('');
  const [typeName, setTypeName] = useState('');
  const [typeShape, setTypeShape] = useState('calendar_time');
  const [typeMaxCapacity, setTypeMaxCapacity] = useState('1');
  const [typeDefaultCapacity, setTypeDefaultCapacity] = useState('1');
  const [typeSameOp, setTypeSameOp] = useState(false);
  const [typeBusy, setTypeBusy] = useState(false);
  const [typeError, setTypeError] = useState<string | null>(null);
  const [typeNotice, setTypeNotice] = useState<string | null>(null);

  const saveResourceType = async (event: FormEvent) => {
    event.preventDefault();
    setTypeError(null);
    setTypeNotice(null);
    setTypeBusy(true);
    try {
      const body: ResourceTypeWriteRequest = {
        key: typeKey.trim(),
        name: typeName.trim(),
        capacityShape: typeShape,
        maxCapacity: Number(typeMaxCapacity) || 1,
        defaultCapacity: Number(typeDefaultCapacity) || 1,
        allowSameOperationOverlap: typeSameOp,
      };
      await operationsApi.createResourceType(body);
      setTypeKey('');
      setTypeName('');
      setTypeNotice('Resource type created.');
      reload();
    } catch (cause) {
      setTypeError(errorText(cause, 'Could not create the resource type.'));
    } finally {
      setTypeBusy(false);
    }
  };

  return {
    typeKey,
    setTypeKey,
    typeName,
    setTypeName,
    typeShape,
    setTypeShape,
    typeMaxCapacity,
    setTypeMaxCapacity,
    typeDefaultCapacity,
    setTypeDefaultCapacity,
    typeSameOp,
    setTypeSameOp,
    typeBusy,
    typeError,
    typeNotice,
    saveResourceType,
  };
}

export interface ResourceFormState {
  resourceTypeId: string;
  setResourceTypeId: (value: string) => void;
  resourceTypeValue: string;
  newResourceName: string;
  setNewResourceName: (value: string) => void;
  resourceDescription: string;
  setResourceDescription: (value: string) => void;
  resourceTimeZone: string;
  setResourceTimeZone: (value: string) => void;
  resourceCalendarId: string;
  setResourceCalendarId: (value: string) => void;
  resourceCapacity: string;
  setResourceCapacity: (value: string) => void;
  resourceLocation: string;
  setResourceLocation: (value: string) => void;
  resourceWeeklyWindows: string;
  setResourceWeeklyWindows: (value: string) => void;
  resourceExceptions: string;
  setResourceExceptions: (value: string) => void;
  resourceBusy: boolean;
  resourceError: string | null;
  resourceNotice: string | null;
  saveResource: (event: FormEvent) => Promise<void>;
}

export function useResourceForm(
  resourceTypes: ResourceType[],
  reload: () => void,
): ResourceFormState {
  const [resourceTypeId, setResourceTypeId] = useState('');
  const [newResourceName, setNewResourceName] = useState('');
  const [resourceDescription, setResourceDescription] = useState('');
  const [resourceTimeZone, setResourceTimeZone] = useState('UTC');
  const [resourceCalendarId, setResourceCalendarId] = useState('');
  const [resourceCapacity, setResourceCapacity] = useState('');
  const [resourceLocation, setResourceLocation] = useState('');
  const [resourceWeeklyWindows, setResourceWeeklyWindows] = useState('[]');
  const [resourceExceptions, setResourceExceptions] = useState('[]');
  const [resourceBusy, setResourceBusy] = useState(false);
  const [resourceError, setResourceError] = useState<string | null>(null);
  const [resourceNotice, setResourceNotice] = useState<string | null>(null);

  const resourceTypeValue =
    resourceTypeId || resourceTypes[0]?.resourceTypeId || '';

  const saveResource = async (event: FormEvent) => {
    event.preventDefault();
    setResourceError(null);
    setResourceNotice(null);
    setResourceBusy(true);
    try {
      const capacity = resourceCapacity.trim()
        ? Number(resourceCapacity)
        : undefined;
      await operationsApi.createResource({
        resourceTypeId: resourceTypeValue,
        name: newResourceName.trim(),
        description: resourceDescription.trim() || null,
        timeZone: resourceTimeZone.trim(),
        calendarId: resourceCalendarId || null,
        capacity,
        location: resourceLocation.trim() || null,
        weeklyWindows: parseJsonArray(resourceWeeklyWindows, 'Weekly windows'),
        exceptions: parseJsonArray<ResourceException>(
          resourceExceptions,
          'Exceptions',
        ),
      });
      setNewResourceName('');
      setResourceDescription('');
      setResourceLocation('');
      setResourceNotice('Resource created.');
      reload();
    } catch (cause) {
      setResourceError(errorText(cause, 'Could not create the resource.'));
    } finally {
      setResourceBusy(false);
    }
  };

  return {
    resourceTypeId,
    setResourceTypeId,
    resourceTypeValue,
    newResourceName,
    setNewResourceName,
    resourceDescription,
    setResourceDescription,
    resourceTimeZone,
    setResourceTimeZone,
    resourceCalendarId,
    setResourceCalendarId,
    resourceCapacity,
    setResourceCapacity,
    resourceLocation,
    setResourceLocation,
    resourceWeeklyWindows,
    setResourceWeeklyWindows,
    resourceExceptions,
    setResourceExceptions,
    resourceBusy,
    resourceError,
    resourceNotice,
    saveResource,
  };
}
